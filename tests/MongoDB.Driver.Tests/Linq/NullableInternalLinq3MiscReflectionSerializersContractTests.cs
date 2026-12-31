/* Copyright 2010-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

// NullabilityInfoContext does not exist on net472, so these contract tests are compiled out there;
// net472 relies on the four-TFM library build (zero warnings) for annotation coverage.
#if NET6_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Linq;
using MongoDB.Driver.Linq.Linq3Implementation;
using MongoDB.Driver.Linq.Linq3Implementation.ExtensionMethods;
using MongoDB.Driver.Linq.Linq3Implementation.Misc;
using MongoDB.Driver.Linq.Linq3Implementation.Reflection;
using Xunit;
using BsonArray = MongoDB.Bson.BsonArray;
using BsonDocument = MongoDB.Bson.BsonDocument;
using BsonNull = MongoDB.Bson.BsonNull;
using BsonType = MongoDB.Bson.BsonType;
using BsonValue = MongoDB.Bson.BsonValue;
using IBsonSerializer = MongoDB.Bson.Serialization.IBsonSerializer;
using L3F = MongoDB.Driver.Linq.Linq3Implementation.SerializerFinders;
using L3S = MongoDB.Driver.Linq.Linq3Implementation.Serializers;
using MethodInfoExtensions = MongoDB.Driver.Linq.Linq3Implementation.Misc.MethodInfoExtensions;
using PropertyInfoExtensions = MongoDB.Driver.Linq.Linq3Implementation.Misc.PropertyInfoExtensions;
using TypeExtensions = MongoDB.Driver.Linq.Linq3Implementation.Misc.TypeExtensions;

namespace MongoDB.Driver.Tests.Linq
{
    // Contract tests for the nullable rollout of the Driver's internal Linq3 Misc, Reflection, Serializers and
    // SerializerFinders types and the Linq3 root files (Pass 2g): annotations that encode a deliberate decision must be
    // visible through reflection. Every type here is internal (reached through the test project's InternalsVisibleTo, or
    // through BindingFlags.NonPublic for private members). These tests never connect to a server, never execute a
    // queryable, register nothing globally (no BsonSerializer.RegisterSerializer, no BsonClassMap.RegisterClassMap) and
    // pin declared nullability states, never TFM-specific values of TFM-conditional reflection members.
    public class NullableInternalLinq3MiscReflectionSerializersContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, string name) =>
            __context.Create(method.GetParameters().Single(p => p.Name == name));

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
        }

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(field);
        }

        private static MethodInfo[] Methods(Type type, string name)
        {
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.Name == name)
                .ToArray();
            methods.Should().NotBeEmpty($"{type.Name}.{name} should exist");
            return methods;
        }

        // Every reference-typed parameter of the method is NotNull except the named ones, which are Nullable. Value types
        // and bare generic type parameters are skipped.
        private static void AssertParameters(MethodBase method, params string[] nullable)
        {
            foreach (var parameter in method.GetParameters())
            {
                var type = parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType() : parameter.ParameterType;
                if (type.IsValueType || type.IsGenericParameter)
                {
                    continue;
                }

                var expected = nullable.Contains(parameter.Name) ? NullabilityState.Nullable : NullabilityState.NotNull;
                __context.Create(parameter).ReadState.Should().Be(expected, $"{method.DeclaringType.Name}.{method.Name} parameter {parameter.Name}");
            }

            foreach (var name in nullable)
            {
                method.GetParameters().Should().Contain(p => p.Name == name, $"{method.DeclaringType.Name}.{method.Name} should have a parameter {name}");
            }
        }

        // The nullable flow attributes (System.Diagnostics.CodeAnalysis) on a parameter or return parameter, as "Name(args)".
        private static string[] FlowAttributes(ParameterInfo parameter) =>
            parameter.CustomAttributes
                .Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis")
                .Select(a => a.AttributeType.Name + "(" + string.Join(",", a.ConstructorArguments.Select(c => c.Value)) + ")")
                .OrderBy(s => s)
                .ToArray();

        // The read states of the nested type arguments, depth first (value types read NotNull, Nullable<T> reads Nullable).
        private static NullabilityState[] GenericArgumentStates(NullabilityInfo info) =>
            info.GenericTypeArguments.SelectMany(a => new[] { a.ReadState }.Concat(GenericArgumentStates(a))).ToArray();

        // The compiler's nullable flag for one position of a member's type (0 oblivious, 1 not annotated, 2 annotated
        // with '?'), falling back to NullableContextAttribute on the member and its declaring types when the per-position
        // NullableAttribute was compressed away. Needed for unconstrained generic positions, where NullabilityInfoContext
        // reports Unknown or Nullable whether or not '?' was written (copied from NullableInternalAuthenticationContractTests.cs).
        private static byte NullableFlag(IEnumerable<CustomAttributeData> attributes, MemberInfo member, int position)
        {
            var attribute = attributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            if (attribute != null)
            {
                var argument = attribute.ConstructorArguments[0];
                return argument.Value is byte b
                    ? b
                    : (byte)((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).ElementAt(position).Value;
            }

            for (var current = member; current != null; current = current.DeclaringType)
            {
                var context = current.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableContextAttribute");
                if (context != null)
                {
                    return (byte)context.ConstructorArguments[0].Value;
                }
            }

            return 0;
        }

        private static byte NullableFlag(ParameterInfo parameter, int position) =>
            NullableFlag(parameter.CustomAttributes, parameter.Member, position);

        private static byte NullableFlag(FieldInfo field, int position) =>
            NullableFlag(field.CustomAttributes, field, position);

        private static byte NullableFlag(PropertyInfo property, int position) =>
            NullableFlag(property.CustomAttributes, property, position);

        // nested positions (array elements, type arguments) that are not NotNull; bare type parameters are skipped (Unknown, TFM-variable)
        private static IEnumerable<string> NestedNotNotNull(NullabilityInfo info, string key)
        {
            var nested = (info.ElementType != null ? new[] { info.ElementType } : Array.Empty<NullabilityInfo>()).Concat(info.GenericTypeArguments);
            foreach (var position in nested)
            {
                if (position.Type.IsGenericParameter)
                {
                    continue;
                }

                if (position.ReadState != NullabilityState.NotNull && Nullable.GetUnderlyingType(position.Type) == null)
                {
                    yield return $"{key} nested {position.Type.Name} is {position.ReadState}";
                }

                foreach (var failure in NestedNotNotNull(position, key))
                {
                    yield return failure;
                }
            }
        }

        private static void CheckPosition(NullabilityInfo info, string key, ICollection<string> visited, ICollection<string> failures, string[] nullable, bool checkWriteState = false)
        {
            if (info.Type.IsValueType || info.Type.IsGenericParameter)
            {
                return;
            }

            visited.Add(key);
            var expected = nullable.Contains(key) ? NullabilityState.Nullable : NullabilityState.NotNull;
            if (info.ReadState != expected)
            {
                failures.Add($"{key} is {info.ReadState}, expected {expected}");
            }

            if (checkWriteState && info.WriteState != expected)
            {
                failures.Add($"{key} write state is {info.WriteState}, expected {expected}");
            }

            foreach (var failure in NestedNotNotNull(info, key))
            {
                failures.Add(failure);
            }
        }

        // every reference-typed position of ALL the members declared by the types, public or not (properties, fields, method
        // and constructor parameters and results; compiler-generated members are skipped; by-ref parameters of a value type or
        // of a bare type parameter are skipped too, the latter pinned through the raw NullableAttribute flags), keyed "Type.Property",
        // "Type.Method(parameter)", "Type.Method()" (return); the methods named "Type.Method" in arityKeyed (overloads whose
        // positions differ) are keyed "Type.Method/N(parameter)" and "Type.Method/N()", N being the parameter count, and those
        // in signatureKeyed (overloads of the same arity) "Type.Method[T1,T2](parameter)", T1, T2 being the parameter type names
        private static List<string> SweepAll(IEnumerable<Type> types, string[] nullable, ICollection<string> failures, string[] arityKeyed = null, string[] signatureKeyed = null)
        {
            var visited = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static bool IsGenerated(MemberInfo m) => m.Name.StartsWith("<") || m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false);
            static bool IsValueByRef(ParameterInfo p) => p.ParameterType.IsByRef && (p.ParameterType.GetElementType().IsValueType || p.ParameterType.GetElementType().IsGenericParameter);
            foreach (var type in types)
            {
                foreach (var property in type.GetProperties(flags).Where(p => !IsGenerated(p)))
                {
                    CheckPosition(__context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable, checkWriteState: property.SetMethod != null);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum && !IsGenerated(f)))
                {
                    CheckPosition(__context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable);
                }

                var methods = type.GetMethods(flags).Where(m => !IsGenerated(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(flags).Where(c => !IsGenerated(c))))
                {
                    var name = signatureKeyed != null && signatureKeyed.Contains($"{type.Name}.{method.Name}")
                        ? $"{method.Name}[{string.Join(",", method.GetParameters().Select(p => p.ParameterType.Name))}]"
                        : arityKeyed != null && arityKeyed.Contains($"{type.Name}.{method.Name}") ? $"{method.Name}/{method.GetParameters().Length}" : method.Name;
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(__context.Create(methodInfo.ReturnParameter), $"{type.Name}.{name}()", visited, failures, nullable);
                    }

                    foreach (var parameter in method.GetParameters().Where(p => !IsValueByRef(p)))
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.{name}({parameter.Name})", visited, failures, nullable);
                    }
                }
            }

            return visited;
        }

        // The implementer's members carry the interface's nullability, nested type arguments included (tuple elements of a
        // value-tuple result too) and the flow attributes (CS8764-CS8767/CS8633 otherwise). The widened parameters, keyed
        // "Method(parameter)", are the deliberate exceptions: Nullable on the implementer and NotNull on the interface (the
        // compiler accepts the wider parameter).
        private static void AssertInterfaceParity(Type implementer, Type @interface, params string[] widenedParameters) =>
            AssertInterfaceParity(implementer, @interface, Array.Empty<string>(), widenedParameters);

        // As above, and the narrowed results, keyed by the interface method name ("get_WriteConcern"), are the deliberate
        // exceptions in the other direction: NotNull on the implementer and Nullable on the interface (the compiler accepts
        // the narrower result). For both: a result the generic interface declares with its own type parameter (TResult,
        // Task<TResult>) is not compared, because NullabilityInfoContext reads such a position of a closed interface
        // TFM-variably; those positions are pinned through the raw InterfaceImpl and NullableAttribute flags instead.
        private static void AssertInterfaceParityWithNarrowedResults(Type implementer, Type @interface, params string[] narrowedResults) =>
            AssertInterfaceParity(implementer, @interface, narrowedResults, Array.Empty<string>());

        private static void AssertInterfaceParity(Type implementer, Type @interface, string[] narrowedResults, string[] widenedParameters)
        {
            var map = implementer.GetInterfaceMap(@interface);
            var narrowedSeen = new List<string>();
            map.InterfaceMethods.Should().NotBeEmpty();
            var widenedSeen = new List<string>();
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var interfaceMethod = map.InterfaceMethods[i];
                var targetMethod = map.TargetMethods[i];
                if (interfaceMethod.ReturnType != typeof(void))
                {
                    var expected = Return(interfaceMethod);
                    var actual = Return(targetMethod);
                    var declaredWithTypeParameter = @interface.IsGenericType
                        && @interface.GetGenericTypeDefinition().GetMethods().Single(m => m.MetadataToken == interfaceMethod.MetadataToken).ReturnType.ContainsGenericParameters;
                    if (narrowedResults.Contains(interfaceMethod.Name))
                    {
                        narrowedSeen.Add(interfaceMethod.Name);
                        actual.ReadState.Should().Be(NullabilityState.NotNull, $"{implementer.Name}.{targetMethod.Name} return (narrowed)");
                        expected.ReadState.Should().Be(NullabilityState.Nullable, $"{@interface.Name}.{interfaceMethod.Name} return (narrowed)");
                    }
                    else if (!declaredWithTypeParameter)
                    {
                        if (!interfaceMethod.ReturnType.IsValueType)
                        {
                            actual.ReadState.Should().Be(expected.ReadState, $"{implementer.Name}.{targetMethod.Name} return vs {@interface.Name}");
                        }

                        GenericArgumentStates(actual).Should().Equal(GenericArgumentStates(expected), $"{implementer.Name}.{targetMethod.Name} return type arguments vs {@interface.Name}");
                    }

                    FlowAttributes(targetMethod.ReturnParameter).Should().Equal(FlowAttributes(interfaceMethod.ReturnParameter), $"{implementer.Name}.{targetMethod.Name} return flow attributes vs {@interface.Name}");
                }

                var interfaceParameters = interfaceMethod.GetParameters();
                var targetParameters = targetMethod.GetParameters();
                for (var j = 0; j < interfaceParameters.Length; j++)
                {
                    FlowAttributes(targetParameters[j]).Should().Equal(FlowAttributes(interfaceParameters[j]), $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} flow attributes vs {@interface.Name}");
                    if (interfaceParameters[j].ParameterType.IsValueType)
                    {
                        continue;
                    }

                    if (widenedParameters.Contains($"{interfaceMethod.Name}({interfaceParameters[j].Name})"))
                    {
                        widenedSeen.Add($"{interfaceMethod.Name}({interfaceParameters[j].Name})");
                        __context.Create(targetParameters[j]).ReadState.Should().Be(NullabilityState.Nullable, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} (widened)");
                        __context.Create(interfaceParameters[j]).ReadState.Should().Be(NullabilityState.NotNull, $"{@interface.Name}.{interfaceMethod.Name} parameter {interfaceParameters[j].Name} (widened)");
                        continue;
                    }

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                }
            }

            widenedSeen.Should().BeEquivalentTo(widenedParameters, $"every widened parameter of {implementer.Name} vs {@interface.Name} should exist");
            narrowedSeen.Should().BeEquivalentTo(narrowedResults, $"every narrowed result of {implementer.Name} vs {@interface.Name} should exist");
        }

        // G20: every method Foo declared by the type that has a FooAsync twin (the same parameter types, either all of them or
        // all but a trailing CancellationToken of the twin; compared by name, so the twins of generic methods match although
        // each declares its own type parameters) is annotated identically: the parameters carry the same nullability, and the
        // Task<T> or ValueTask<T> element of FooAsync carries Foo's return nullability, including the element states of a
        // value-tuple result such as the SASL steps' (byte[]? BytesToSendToServer, ISaslStep? NextStep) (the raw flag for a
        // bare type parameter, whose NullabilityInfo state is TFM-variable). A generic FooAsync<T> pairs only with a generic
        // Foo<T> (so MongoQueryProvider's Execute<TResult>(Expression) is the twin, not the non-generic Execute(Expression)).
        // Returns the number of twin pairs compared.
        private static int AssertAsyncTwinParity(Type type)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var methods = type.GetMethods(flags);
            var pairs = 0;
            foreach (var asyncMethod in methods.Where(m => m.Name.EndsWith("Async")))
            {
                var allAsyncParameters = asyncMethod.GetParameters();
                var syncName = asyncMethod.Name.Substring(0, asyncMethod.Name.Length - "Async".Length);
                static bool SameTypes(IEnumerable<ParameterInfo> x, IEnumerable<ParameterInfo> y) =>
                    x.Select(p => p.ParameterType.ToString()).SequenceEqual(y.Select(p => p.ParameterType.ToString()));
                var withoutToken = allAsyncParameters.Length > 0 && allAsyncParameters[allAsyncParameters.Length - 1].ParameterType == typeof(CancellationToken)
                    ? allAsyncParameters.Take(allAsyncParameters.Length - 1).ToArray()
                    : allAsyncParameters;
                bool IsTwin(MethodInfo m, IEnumerable<ParameterInfo> parameters) =>
                    m.Name == syncName && m.IsGenericMethodDefinition == asyncMethod.IsGenericMethodDefinition && SameTypes(m.GetParameters(), parameters);
                var syncMethod = methods.SingleOrDefault(m => IsTwin(m, withoutToken)) ?? methods.SingleOrDefault(m => IsTwin(m, allAsyncParameters));
                if (syncMethod == null)
                {
                    continue;
                }

                pairs++;
                var syncParameters = syncMethod.GetParameters();
                for (var i = 0; i < syncParameters.Length; i++)
                {
                    var because = $"{type.Name}.{asyncMethod.Name} parameter {allAsyncParameters[i].Name} vs {syncName}";
                    if (syncParameters[i].ParameterType.IsGenericParameter)
                    {
                        NullableFlag(allAsyncParameters[i], 0).Should().Be(NullableFlag(syncParameters[i], 0), because);
                    }
                    else if (!syncParameters[i].ParameterType.IsValueType)
                    {
                        var syncInfo = __context.Create(syncParameters[i]);
                        var asyncInfo = __context.Create(allAsyncParameters[i]);
                        asyncInfo.ReadState.Should().Be(syncInfo.ReadState, because);
                        GenericArgumentStates(asyncInfo).Should().Equal(GenericArgumentStates(syncInfo), because);
                    }
                }

                if (syncMethod.ReturnType == typeof(void))
                {
                    continue;
                }

                var resultBecause = $"{type.Name}.{asyncMethod.Name} Task element vs the {syncName} return";
                asyncMethod.ReturnType.IsGenericType.Should().BeTrue(resultBecause);
                new[] { typeof(Task<>), typeof(ValueTask<>) }.Should().Contain(asyncMethod.ReturnType.GetGenericTypeDefinition(), resultBecause);
                if (syncMethod.ReturnType.IsGenericParameter)
                {
                    NullableFlag(asyncMethod.ReturnParameter, 1).Should().Be(NullableFlag(syncMethod.ReturnParameter, 0), resultBecause);
                }
                else
                {
                    var syncResult = Return(syncMethod);
                    var asyncElement = Return(asyncMethod).GenericTypeArguments[0];
                    if (!syncMethod.ReturnType.IsValueType)
                    {
                        asyncElement.ReadState.Should().Be(syncResult.ReadState, resultBecause);
                    }

                    GenericArgumentStates(asyncElement).Should().Equal(GenericArgumentStates(syncResult), resultBecause);
                }
            }

            return pairs;
        }

        private static Type Nested(Type type, string name)
        {
            var nested = type.GetNestedType(name, BindingFlags.NonPublic);
            nested.Should().NotBeNull($"{type.Name}.{name} should exist");
            return nested;
        }

        // The nullable flags stored on the InterfaceImpl metadata row of `type` for its implementation of the generic interface
        // `interfaceDefinition` (System.Reflection does not expose them; position 0 is the interface itself, position 1 its first
        // type argument, ...), falling back to the type's NullableContextAttribute (0 = oblivious) when the row has no
        // NullableAttribute (copied from NullableInternalAuthenticationContractTests.cs).
        private static byte InterfaceImplNullableFlag(Type type, Type interfaceDefinition, int position)
        {
            using var peReader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(type.Assembly.Location));
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
            var definition = reader.GetTypeDefinition(System.Reflection.Metadata.Ecma335.MetadataTokens.TypeDefinitionHandle(type.MetadataToken));
            string Name(System.Reflection.Metadata.EntityHandle handle) => handle.Kind == System.Reflection.Metadata.HandleKind.TypeDefinition
                ? reader.GetString(reader.GetTypeDefinition((System.Reflection.Metadata.TypeDefinitionHandle)handle).Name)
                : reader.GetString(reader.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)handle).Name);
            foreach (var implementation in definition.GetInterfaceImplementations().Select(reader.GetInterfaceImplementation))
            {
                if (implementation.Interface.Kind != System.Reflection.Metadata.HandleKind.TypeSpecification)
                {
                    continue;
                }

                var signature = reader.GetBlobReader(reader.GetTypeSpecification((System.Reflection.Metadata.TypeSpecificationHandle)implementation.Interface).Signature);
                signature.ReadSignatureTypeCode().Should().Be(System.Reflection.Metadata.SignatureTypeCode.GenericTypeInstance);
                signature.ReadSignatureTypeCode();
                if (Name(signature.ReadTypeHandle()) != interfaceDefinition.Name)
                {
                    continue;
                }

                foreach (var attribute in implementation.GetCustomAttributes().Select(reader.GetCustomAttribute))
                {
                    var constructor = attribute.Constructor;
                    var attributeType = constructor.Kind == System.Reflection.Metadata.HandleKind.MethodDefinition
                        ? reader.GetTypeDefinition(reader.GetMethodDefinition((System.Reflection.Metadata.MethodDefinitionHandle)constructor).GetDeclaringType()).Name
                        : reader.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)reader.GetMemberReference((System.Reflection.Metadata.MemberReferenceHandle)constructor).Parent).Name;
                    if (reader.GetString(attributeType) != "NullableAttribute")
                    {
                        continue;
                    }

                    var blob = reader.GetBlobReader(attribute.Value);
                    blob.ReadUInt16(); // prolog
                    if (blob.Length == 5)
                    {
                        return blob.ReadByte(); // NullableAttribute(byte): one flag for every position
                    }

                    var count = blob.ReadInt32(); // NullableAttribute(byte[])
                    var flags = Enumerable.Range(0, count).Select(_ => blob.ReadByte()).ToArray();
                    return flags[position];
                }

                return NullableFlag(Array.Empty<CustomAttributeData>(), type, position);
            }

            throw new InvalidOperationException($"{type.Name} does not implement {interfaceDefinition.Name}");
        }

        // The compiler's nullable flags for the base type of a class (position 0 is the base type itself, position 1 its
        // first type argument, depth first), read from the NullableAttribute on the TypeDef metadata row (it describes only
        // the extends clause; interfaces carry their own on the InterfaceImpl rows, see InterfaceImplNullableFlag). A
        // compressed NullableAttribute(byte) is returned as a one-element array (one flag for every position); without a
        // NullableAttribute the nearest NullableContextAttribute applies (0 = oblivious), also as a one-element array.
        // NullabilityInfoContext does not cover base types.
        private static byte[] BaseTypeNullableFlags(Type type)
        {
            var attribute = type.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            if (attribute != null)
            {
                var argument = attribute.ConstructorArguments[0];
                return argument.Value is byte b
                    ? new[] { b }
                    : ((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).Select(a => (byte)a.Value).ToArray();
            }

            return new[] { NullableFlag(Array.Empty<CustomAttributeData>(), type, 0) };
        }

        // Whether the generic type parameter of a generic type definition carries the notnull constraint: the compiler
        // stores it as a NullableAttribute(1) on the GenericParam metadata row (2 for an unconstrained type parameter in an
        // annotated context, 0 oblivious), omitted when it equals the declaring type's NullableContextAttribute.
        // NullabilityInfoContext does not cover type parameters.
        private static bool GenericParameterNotNull(Type typeDefinition, string typeParameterName)
        {
            var typeParameter = typeDefinition.GetGenericArguments().Single(p => p.Name == typeParameterName);
            typeParameter.IsGenericParameter.Should().BeTrue($"{typeDefinition.Name}.{typeParameterName} should be a type parameter of a generic type definition");
            var attribute = typeParameter.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            var flag = attribute != null
                ? (byte)attribute.ConstructorArguments[0].Value
                : NullableFlag(Array.Empty<CustomAttributeData>(), typeDefinition, 0);
            return flag == 1;
        }

        // The nullable flag of the single where-clause constraint type of a generic type definition's type parameter, stored as
        // a NullableAttribute on the GenericParamConstraint metadata row (System.Reflection does not expose it); 1 = not
        // annotated, 2 = annotated. Adapted from NullableRootFacadesContractTests.ConstraintNullableFlag (method type parameters).
        private static byte TypeConstraintNullableFlag(Type typeDefinition, string typeParameterName)
        {
            using var peReader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(typeDefinition.Assembly.Location));
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
            var definition = reader.GetTypeDefinition(System.Reflection.Metadata.Ecma335.MetadataTokens.TypeDefinitionHandle(typeDefinition.MetadataToken));
            var typeParameter = definition.GetGenericParameters().Select(reader.GetGenericParameter).Single(p => reader.GetString(p.Name) == typeParameterName);
            var constraint = reader.GetGenericParameterConstraint(typeParameter.GetConstraints().Single());
            foreach (var attribute in constraint.GetCustomAttributes().Select(reader.GetCustomAttribute))
            {
                var attributeTypeName = attribute.Constructor.Kind == System.Reflection.Metadata.HandleKind.MethodDefinition
                    ? reader.GetString(reader.GetTypeDefinition(reader.GetMethodDefinition((System.Reflection.Metadata.MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()).Name)
                    : reader.GetMemberReference((System.Reflection.Metadata.MemberReferenceHandle)attribute.Constructor).Parent is var parent && parent.Kind == System.Reflection.Metadata.HandleKind.TypeReference
                        ? reader.GetString(reader.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)parent).Name)
                        : null;
                if (attributeTypeName != "NullableAttribute")
                {
                    continue;
                }

                var blob = reader.GetBlobReader(attribute.Value);
                blob.ReadUInt16(); // prolog
                if (blob.Length == 5)
                {
                    return blob.ReadByte(); // NullableAttribute(byte)
                }

                blob.ReadInt32(); // NullableAttribute(byte[]): the length, then the top-level flag first
                return blob.ReadByte();
            }

            return NullableFlag(Array.Empty<CustomAttributeData>(), typeDefinition, 0);
        }

        // The single compiler-generated method for a local function of the type (its name contains the local function's name).
        private static MethodInfo LocalFunction(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            return type.GetMethods(flags).Single(m => m.Name.StartsWith("<") && m.Name.Contains("g__" + name + "|"));
        }

        // The flow attributes of every parameter and return parameter of every method and constructor declared by the types
        // (compiler-generated local-function methods included), as "Type.Method(parameter): Attribute(args)".
        private static List<string> AllFlowAttributes(IEnumerable<Type> types)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var result = new List<string>();
            foreach (var type in types)
            {
                foreach (var method in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
                {
                    var parameters = method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>());
                    foreach (var parameter in parameters)
                    {
                        foreach (var attribute in FlowAttributes(parameter))
                        {
                            result.Add($"{type.Name}.{method.Name}({(string.IsNullOrEmpty(parameter.Name) ? "return" : parameter.Name)}): {attribute}");
                        }
                    }
                }
            }

            return result;
        }

        [Fact]
        public void Helpers_self_check()
        {
            // FieldValueSerializerHelper.IEnumerableSerializer<TItem> : SerializerBase<IEnumerable<TItem>?> (1k row 100)
            var enumerableSerializer = typeof(FieldValueSerializerHelper).GetNestedType("IEnumerableSerializer`1", BindingFlags.NonPublic);
            enumerableSerializer.Should().NotBeNull();
            BaseTypeNullableFlags(enumerableSerializer).Should().Equal(0, 2, 1);
            // the Bson ImmutableDictionarySerializer<TKey, TValue> declares where TKey : notnull and leaves TValue unconstrained
            GenericParameterNotNull(typeof(ImmutableDictionarySerializer<,>), "TKey").Should().BeTrue();
            GenericParameterNotNull(typeof(ImmutableDictionarySerializer<,>), "TValue").Should().BeFalse();
            LocalFunction(typeof(NameGenerator), "IsValidVarName").ReturnType.Should().Be(typeof(bool));
        }

        // ---- Task 1: the Misc type, method and expression helpers, ExpressionExtensions and ReflectionHelper ----

        private sealed class OtherDocument
        {
            public int Value { get; set; }
        }

        private static Exception SomeLinqOnlyStub() => CustomLinqExtensionMethodHelper.CreateNotSupportedException();

        // every type declared in the 20 Task 1 files, the two private nested visitors of PartialEvaluator included
        // (compiler-generated closures and local-function methods are skipped by the sweep)
        private static Type[] Task1Types() => new[]
        {
            typeof(TypeExtensions), typeof(MethodInfoExtensions), typeof(PropertyInfoExtensions), typeof(ConstructorInfoExtensions),
            typeof(MethodCallExpressionExtensions), typeof(LambdaExpressionExtensions), typeof(ExpressionHelper), typeof(BsonTypeExtensions),
            typeof(AsReadOnlyListExtensions), typeof(ReferenceEqualityComparer<>), typeof(Grouping<,>), typeof(NameGenerator),
            typeof(CustomLinqExtensionMethodHelper), typeof(ExpressionReplacer), typeof(ExpressionIsReferencedVisitor),
            typeof(ClrCompatExpressionRewriter), typeof(PartialEvaluator), Nested(typeof(PartialEvaluator), "SubtreeEvaluator"),
            Nested(typeof(PartialEvaluator), "Nominator"), typeof(LinqExpressionPreprocessor), typeof(ExpressionExtensions),
            typeof(ReflectionHelper)
        };

        private static readonly string[] __task1ArityKeyed = { "TypeExtensions.IsNullableEnum", "ConstructorInfoExtensions.IsOneOf" };
        private static readonly string[] __task1SignatureKeyed = { "TypeExtensions.TryGetGenericInterface", "MethodInfoExtensions.IsOneOf" };

        // the nullable reference positions: G4, the 24 TypeExtensions and 6 MethodInfoExtensions bool-plus-out helpers and
        // ExpressionExtensions.IsConvert ([NotNullWhen(true)] out T?; the out is null on the false path); G18,
        // TypeExtensions.GetDefaultValue (the boxed default, null for a reference type); G1, the MethodInfoExtensions Is/IsOneOf
        // comparands (TFM-conditional reflection members are null on some target frameworks; Is tests comparand != null);
        // G14, the ConstructorInfoExtensions receivers and comparands (the bodies only compare with ==; 2i passes the nullable
        // NewExpression.Constructor), NameGenerator.GetVarName (IsValidVarName tests name != null) and
        // CustomLinqExtensionMethodHelper.CreateNotSupportedException (the BCL [CallerMemberName] string? = null shape); G3, the
        // four ExpressionVisitor.Visit overrides ([return: NotNullIfNotNull], the net6.0+ BCL shape); G7,
        // ExpressionExtensions.Evaluate (ConstantExpression.Value and DynamicInvoke results)
        private static string[] Task1Nullable() => new[]
        {
            "TypeExtensions.GetDefaultValue()",
            "TypeExtensions.ImplementsDictionaryInterface(keyType)", "TypeExtensions.ImplementsDictionaryInterface(valueType)",
            "TypeExtensions.ImplementsIEnumerable(itemType)", "TypeExtensions.ImplementsIList(itemType)",
            "TypeExtensions.ImplementsIOrderedEnumerable(itemType)", "TypeExtensions.ImplementsIOrderedQueryable(itemType)",
            "TypeExtensions.ImplementsIQueryable(itemType)", "TypeExtensions.ImplementsISet(itemType)",
            "TypeExtensions.IsArray(itemType)", "TypeExtensions.IsEnum(underlyingType)",
            "TypeExtensions.IsEnumOrNullableEnum(enumType)", "TypeExtensions.IsEnumOrNullableEnum(underlyingType)",
            "TypeExtensions.IsNullable(valueType)", "TypeExtensions.IsNullableEnum/2(enumType)",
            "TypeExtensions.IsNullableEnum/3(enumType)", "TypeExtensions.IsNullableEnum/3(underlyingType)",
            "TypeExtensions.TryGetGenericInterface[Type,Type,Type&](genericInterface)",
            "TypeExtensions.TryGetGenericInterface[Type,Type[],Type&](genericInterface)",
            "TypeExtensions.TryGetIEnumerableGenericInterface(ienumerableGenericInterface)",
            "TypeExtensions.TryGetIListGenericInterface(ilistGenericInterface)",
            "TypeExtensions.TryGetIOrderedEnumerableGenericInterface(iorderedEnumerableGenericInterface)",
            "TypeExtensions.TryGetIOrderedQueryableGenericInterface(iorderedQueryableGenericInterface)",
            "TypeExtensions.TryGetIQueryableGenericInterface(iqueryableGenericInterface)",
            "TypeExtensions.TryGetISetGenericInterface(isetGenericInterface)",
            "MethodInfoExtensions.Has1GenericArgument(genericArgument)",
            "MethodInfoExtensions.Has2Parameters(parameter1)", "MethodInfoExtensions.Has2Parameters(parameter2)",
            "MethodInfoExtensions.Has3Parameters(parameter1)", "MethodInfoExtensions.Has3Parameters(parameter2)", "MethodInfoExtensions.Has3Parameters(parameter3)",
            "MethodInfoExtensions.Is(comparand)",
            "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo](comparand1)", "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo](comparand2)",
            "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo,MethodInfo](comparand1)", "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo,MethodInfo](comparand2)",
            "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo,MethodInfo](comparand3)",
            "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo,MethodInfo,MethodInfo](comparand1)", "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo,MethodInfo,MethodInfo](comparand2)",
            "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo,MethodInfo,MethodInfo](comparand3)", "MethodInfoExtensions.IsOneOf[MethodInfo,MethodInfo,MethodInfo,MethodInfo,MethodInfo](comparand4)",
            "ConstructorInfoExtensions.Is(constructor)", "ConstructorInfoExtensions.Is(comparand)",
            "ConstructorInfoExtensions.IsOneOf/2(constructor)",
            "ConstructorInfoExtensions.IsOneOf/3(constructor)", "ConstructorInfoExtensions.IsOneOf/3(comparand1)", "ConstructorInfoExtensions.IsOneOf/3(comparand2)",
            "ConstructorInfoExtensions.IsOneOf/4(constructor)", "ConstructorInfoExtensions.IsOneOf/4(comparand1)", "ConstructorInfoExtensions.IsOneOf/4(comparand2)",
            "ConstructorInfoExtensions.IsOneOf/4(comparand3)",
            "ConstructorInfoExtensions.IsOneOf/5(constructor)", "ConstructorInfoExtensions.IsOneOf/5(comparand1)", "ConstructorInfoExtensions.IsOneOf/5(comparand2)",
            "ConstructorInfoExtensions.IsOneOf/5(comparand3)", "ConstructorInfoExtensions.IsOneOf/5(comparand4)",
            "NameGenerator.GetVarName(symbolName)",
            "CustomLinqExtensionMethodHelper.CreateNotSupportedException(methodName)",
            "ExpressionReplacer.Visit()", "ExpressionReplacer.Visit(node)",
            "ExpressionIsReferencedVisitor.Visit()", "ExpressionIsReferencedVisitor.Visit(node)",
            "SubtreeEvaluator.Visit()", "SubtreeEvaluator.Visit(expression)",
            "Nominator.Visit()", "Nominator.Visit(expression)",
            "ExpressionExtensions.Evaluate()", "ExpressionExtensions.IsConvert(operand)"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var nullable = Task1Nullable();
            nullable.Should().HaveCount(68).And.OnlyHaveUniqueItems(); // TypeExtensions 25, MethodInfoExtensions 16, ConstructorInfoExtensions 15, the rest 12

            var failures = new List<string>();
            var visited = SweepAll(Task1Types(), nullable, failures, __task1ArityKeyed, __task1SignatureKeyed);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(244); // every reference position of the 22 types (independent of the annotations; bare type parameters are skipped):
            // TypeExtensions 84 (3 fields), MethodInfoExtensions 30, PropertyInfoExtensions 16, ConstructorInfoExtensions 16,
            // MethodCallExpressionExtensions 2, LambdaExpressionExtensions 6, ExpressionHelper 5, BsonTypeExtensions 0,
            // AsReadOnlyListExtensions 4, ReferenceEqualityComparer 1, Grouping 4, NameGenerator 5, CustomLinqExtensionMethodHelper 2,
            // ExpressionReplacer 10, ExpressionIsReferencedVisitor 6, ClrCompatExpressionRewriter 5, PartialEvaluator 3,
            // SubtreeEvaluator 17, Nominator 12, LinqExpressionPreprocessor 2, ExpressionExtensions 12, ReflectionHelper 2
        }

        [Fact]
        public void Task1_pins()
        {
            // G19: [NotNullWhen(true)] on every G4 out (24 TypeExtensions, 6 MethodInfoExtensions, ExpressionExtensions.IsConvert
            // and ClrCompatExpressionRewriter's TryUnwrapSpanImplicitCast local function), on NameGenerator's IsValidVarName
            // local function (a Ruling: GetVarName returns the name it accepted); [MaybeNullWhen(false)] on
            // TryGetConstantValue (G7: the attribute claims non-null on the true path, but a null constant is handed out there
            // with true, through the deliberate pass-through `!`); [NotNullIfNotNull] on the four Visit returns (G3); none on
            // ReferenceEqualityComparer<T>.GetHashCode (a Ruling: the plan's [DisallowNull], the net6.0+ BCL IEqualityComparer<T> shape, warns CS8767 on net472 against the oblivious interface; a plain T is accepted by both)
            var flowAttributes = AllFlowAttributes(Task1Types());
            flowAttributes.Count(a => a.EndsWith(": NotNullWhenAttribute(True)")).Should().Be(33);
            flowAttributes.Where(a => a.StartsWith("TypeExtensions.")).Should().HaveCount(24).And.OnlyContain(a => a.EndsWith(": NotNullWhenAttribute(True)"));
            flowAttributes.Where(a => a.StartsWith("MethodInfoExtensions.")).Should().HaveCount(6).And.OnlyContain(a => a.EndsWith(": NotNullWhenAttribute(True)"));
            flowAttributes.Should().Contain("ExpressionExtensions.IsConvert(operand): NotNullWhenAttribute(True)");
            flowAttributes.Should().Contain("ExpressionExtensions.TryGetConstantValue(value): MaybeNullWhenAttribute(False)");
            flowAttributes.Should().Contain(a => a.StartsWith("ClrCompatExpressionRewriter.<VisitMethodCall>g__TryUnwrapSpanImplicitCast") && a.EndsWith("(result): NotNullWhenAttribute(True)"));
            flowAttributes.Should().Contain(a => a.StartsWith("NameGenerator.<GetVarName>g__IsValidVarName") && a.EndsWith("(name): NotNullWhenAttribute(True)"));
            flowAttributes.Should().Contain("ExpressionReplacer.Visit(return): NotNullIfNotNullAttribute(node)");
            flowAttributes.Should().Contain("ExpressionIsReferencedVisitor.Visit(return): NotNullIfNotNullAttribute(node)");
            flowAttributes.Should().Contain("SubtreeEvaluator.Visit(return): NotNullIfNotNullAttribute(expression)");
            flowAttributes.Should().Contain("Nominator.Visit(return): NotNullIfNotNullAttribute(expression)");
            flowAttributes.Should().NotContain(a => a.StartsWith("ReferenceEqualityComparer`1."));
            flowAttributes.Should().HaveCount(38); // 33 NotNullWhen + 1 MaybeNullWhen + 4 NotNullIfNotNull

            // the local functions' nullable inputs and outs (they are skipped by the sweep)
            var tryUnwrap = LocalFunction(typeof(ClrCompatExpressionRewriter), "TryUnwrapSpanImplicitCast");
            AssertParameters(tryUnwrap, "result");
            AssertParameters(LocalFunction(typeof(NameGenerator), "IsValidVarName"), "name");

            // raw flags for the generic positions (NullabilityInfoContext reads a bare type parameter as Unknown, TFM-variably):
            // G7, GetConstantValue<TValue> and the TryGetConstantValue out stay bare TValue (caller-chosen, flag 1); G8,
            // PartialEvaluator's IsConstant<T>/BothAreConstant<T> out T? (flag 2; every caller uses <bool>); G18,
            // GetDefaultValueGeneric<TValue> returns TValue? (flag 2); ReferenceEqualityComparer<T>.Equals(T? x, T? y) (flag 2)
            // (the net6.0+ BCL IEqualityComparer<T> shape) and GetHashCode(T obj) (flag 1)
            NullableFlag(Methods(typeof(ExpressionExtensions), "GetConstantValue").Single().ReturnParameter, 0).Should().Be(1);
            var tryGetConstantValue = Methods(typeof(ExpressionExtensions), "TryGetConstantValue").Single();
            NullableFlag(tryGetConstantValue.GetParameters().Single(p => p.Name == "value"), 0).Should().Be(1);
            AssertParameters(tryGetConstantValue);
            AssertParameters(Methods(typeof(ExpressionExtensions), "GetConstantValue").Single());
            var subtreeEvaluator = Nested(typeof(PartialEvaluator), "SubtreeEvaluator");
            NullableFlag(Methods(subtreeEvaluator, "IsConstant").Single().GetParameters().Single(p => p.Name == "constantValue"), 0).Should().Be(2);
            var bothAreConstant = Methods(subtreeEvaluator, "BothAreConstant").Single();
            NullableFlag(bothAreConstant.GetParameters().Single(p => p.Name == "constantValue1"), 0).Should().Be(2);
            NullableFlag(bothAreConstant.GetParameters().Single(p => p.Name == "constantValue2"), 0).Should().Be(2);
            NullableFlag(Methods(typeof(TypeExtensions), "GetDefaultValueGeneric").Single().ReturnParameter, 0).Should().Be(2);
            var comparerEquals = Methods(typeof(ReferenceEqualityComparer<>), "Equals").Single(m => m.GetParameters().Length == 2);
            NullableFlag(comparerEquals.GetParameters()[0], 0).Should().Be(2);
            NullableFlag(comparerEquals.GetParameters()[1], 0).Should().Be(2);
            NullableFlag(Methods(typeof(ReferenceEqualityComparer<>), "GetHashCode").Single().GetParameters()[0], 0).Should().Be(1);

            // G3: the visitors' entry points and the partial evaluator keep non-null results (through [NotNullIfNotNull])
            AssertParameters(Methods(typeof(ExpressionReplacer), "Replace").Single());
            Return(Methods(typeof(ExpressionReplacer), "Replace").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(PartialEvaluator), "EvaluatePartially").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(LinqExpressionPreprocessor), "Preprocess").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(ClrCompatExpressionRewriter), "Rewrite").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // G7: GetCollectionInfoFromQueryable stays non-null in and out (its tuple elements too)
            var getCollectionInfo = Methods(typeof(ExpressionExtensions), "GetCollectionInfoFromQueryable").Single();
            AssertParameters(getCollectionInfo);
            GenericArgumentStates(Return(getCollectionInfo)).Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull);

            // the type and method helpers that stay non-null in and out (row 80 or a guard)
            Return(Methods(typeof(TypeExtensions), "GetIEnumerableGenericInterface").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(TypeExtensions), "Is").Single());
            AssertParameters(Methods(typeof(PropertyInfoExtensions), "Is").Single());
            AssertParameters(Methods(typeof(MethodInfoExtensions), "IsOneOf").Single(m => m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType != typeof(MethodInfo)));
            Return(Methods(typeof(ReflectionHelper), "GetCollectionElementType").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(NameGenerator), "GetVarName").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(NameGenerator), "GetParameterName").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ReferenceEqualityComparer<>), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task1_interface_parity()
        {
            // the BCL IEqualityComparer<T> and IGrouping<TKey, TElement> positions read TFM-variably through
            // NullabilityInfoContext (2e T3 R3), so the implementations are pinned through the sweep, the raw flags above and
            // the InterfaceImpl rows: the type argument is the class's own type parameter, not annotated (flag 1)
            InterfaceImplNullableFlag(typeof(ReferenceEqualityComparer<>), typeof(IEqualityComparer<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(Grouping<,>), typeof(IGrouping<,>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(Grouping<,>), typeof(IGrouping<,>), 2).Should().Be(1);
            var grouping = typeof(Grouping<,>);
            Return(Methods(grouping, "GetEnumerator").Single(m => m.ReturnType.IsGenericType)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(grouping.GetConstructors().Single());
        }

        [Fact]
        public void TypeExtensions_out_helpers_return_null_outs_on_the_false_path()
        {
            typeof(int).IsNullable(out var valueType).Should().BeFalse();
            valueType.Should().BeNull();
            typeof(int?).IsNullable(out valueType).Should().BeTrue();
            valueType.Should().Be(typeof(int));

            typeof(List<int>).TryGetIEnumerableGenericInterface(out var ienumerable).Should().BeTrue();
            ienumerable.Should().Be(typeof(IEnumerable<int>));
            typeof(int).TryGetIEnumerableGenericInterface(out ienumerable).Should().BeFalse();
            ienumerable.Should().BeNull();
            typeof(int[]).GetIEnumerableGenericInterface().Should().Be(typeof(IEnumerable<int>));

            typeof(int).IsArray(out var itemType).Should().BeFalse();
            itemType.Should().BeNull();
            typeof(int[]).IsArray(out itemType).Should().BeTrue();
            itemType.Should().Be(typeof(int));

            typeof(DayOfWeek?).IsEnumOrNullableEnum(out var enumType, out var underlyingType).Should().BeTrue();
            enumType.Should().Be(typeof(DayOfWeek));
            underlyingType.Should().Be(typeof(int));
            typeof(string).IsEnumOrNullableEnum(out enumType, out underlyingType).Should().BeFalse();
            enumType.Should().BeNull();
            underlyingType.Should().BeNull();

            typeof(Dictionary<string, int>).ImplementsDictionaryInterface(out var keyType, out var dictionaryValueType).Should().BeTrue();
            keyType.Should().Be(typeof(string));
            dictionaryValueType.Should().Be(typeof(int));
            typeof(List<int>).ImplementsDictionaryInterface(out keyType, out dictionaryValueType).Should().BeFalse();
            keyType.Should().BeNull();
            dictionaryValueType.Should().BeNull();

            // G18: the boxed default
            typeof(int).GetDefaultValue().Should().Be(0);
            typeof(string).GetDefaultValue().Should().BeNull();
        }

        [Fact]
        public void MethodInfoExtensions_and_ConstructorInfoExtensions_accept_null_comparands()
        {
            var trim = typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes);
            trim.Is(null).Should().BeFalse();
            trim.IsOneOf(null, trim).Should().BeTrue();
            trim.IsOneOf(null, null, null).Should().BeFalse();
            var select = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.Select));
            select.MakeGenericMethod(typeof(int), typeof(int)).Is(select).Should().BeTrue("a constructed generic method matches its definition");

            trim.Has1GenericArgument(out var genericArgument).Should().BeFalse();
            genericArgument.Should().BeNull();
            trim.Has2Parameters(out var parameter1, out var parameter2).Should().BeFalse();
            parameter1.Should().BeNull();
            parameter2.Should().BeNull();

            var constructor = typeof(OtherDocument).GetConstructor(Type.EmptyTypes);
            ((ConstructorInfo)null).Is(constructor).Should().BeFalse("the nullable NewExpression.Constructor of new S() matches no constant");
            constructor.Is(null).Should().BeFalse();
            ((ConstructorInfo)null).IsOneOf(constructor, constructor).Should().BeFalse();
            constructor.IsOneOf(null, constructor).Should().BeTrue();
            ((ConstructorInfo)null).IsOneOf(new[] { constructor }).Should().BeFalse();
        }

        [Fact]
        public void ExpressionExtensions_hand_out_a_null_constant_and_report_non_constants()
        {
            var containing = Expression.Constant(0);
            var nullConstant = Expression.Constant(null, typeof(string));

            // G7: the bare-generic hole, pinned as behavior: a null constant is handed out as default(TValue)
            nullConstant.GetConstantValue<string>(containing).Should().BeNull();
            nullConstant.TryGetConstantValue<string>(containing, out var value).Should().BeTrue();
            value.Should().BeNull();
            Expression.Parameter(typeof(int)).TryGetConstantValue<int>(containing, out var intValue).Should().BeFalse();
            intValue.Should().Be(0);
            Record.Exception(() => Expression.Parameter(typeof(int), "x").GetConstantValue<int>(containing)).Should().BeOfType<ExpressionNotSupportedException>();

            nullConstant.Evaluate().Should().BeNull();
            Expression.Add(Expression.Constant(1), Expression.Constant(2)).Evaluate().Should().Be(3);

            var parameter = Expression.Parameter(typeof(int), "p");
            Expression.Convert(parameter, typeof(long)).IsConvert(out var operand).Should().BeTrue();
            operand.Should().BeSameAs(parameter);
            parameter.IsConvert(out operand).Should().BeFalse();
            operand.Should().BeNull();
        }

        [Fact]
        public void Visitors_replace_and_return_null_for_a_null_node()
        {
            var original = Expression.Parameter(typeof(int), "a");
            var replacement = Expression.Parameter(typeof(int), "b");
            var node = Expression.Add(original, Expression.Constant(1));

            var replaced = (BinaryExpression)ExpressionReplacer.Replace(node, original, replacement);
            replaced.Left.Should().BeSameAs(replacement);

            var replacer = (ExpressionReplacer)Activator.CreateInstance(typeof(ExpressionReplacer), BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { original, replacement }, null);
            replacer.Visit((Expression)null).Should().BeNull();

            ExpressionIsReferencedVisitor.IsReferenced(node, original).Should().BeTrue();
            ExpressionIsReferencedVisitor.IsReferenced(node, replacement).Should().BeFalse();
            new ExpressionIsReferencedVisitor(original).Visit((Expression)null).Should().BeNull();

            // G3/G8: the partial evaluator folds constants and keeps parameters; its visitors return null for null
            var predicate = Expression.AndAlso(Expression.Constant(true), Expression.Equal(original, Expression.Constant(1)));
            var evaluated = PartialEvaluator.EvaluatePartially(predicate);
            evaluated.NodeType.Should().Be(ExpressionType.Equal);
            var captured = 42;
            Expression<Func<int, bool>> lambda = x => x == captured;
            var folded = (LambdaExpression)LinqExpressionPreprocessor.Preprocess(lambda);
            ((BinaryExpression)folded.Body).Right.Should().BeOfType<ConstantExpression>().Which.Value.Should().Be(42);

            var subtreeEvaluator = (ExpressionVisitor)Activator.CreateInstance(Nested(typeof(PartialEvaluator), "SubtreeEvaluator"), BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { new HashSet<Expression>() }, null);
            subtreeEvaluator.Visit((Expression)null).Should().BeNull();
            var nominator = (ExpressionVisitor)Activator.CreateInstance(Nested(typeof(PartialEvaluator), "Nominator"), nonPublic: true);
            nominator.Visit((Expression)null).Should().BeNull();

            ClrCompatExpressionRewriter.Rewrite(node).Should().BeSameAs(node);
            var tryUnwrap = LocalFunction(typeof(ClrCompatExpressionRewriter), "TryUnwrapSpanImplicitCast");
            var arguments = new object[] { node, null };
            ((bool)tryUnwrap.Invoke(null, arguments)).Should().BeFalse();
            arguments[1].Should().BeNull();
        }

        [Fact]
        public void NameGenerator_and_CustomLinqExtensionMethodHelper_handle_absent_names()
        {
            var nameGenerator = new NameGenerator();
            nameGenerator.GetVarName(null).Should().Be("v__0");
            nameGenerator.GetVarName("x").Should().Be("x");
            nameGenerator.GetVarName("X").Should().Be("v__1");
            nameGenerator.GetParameterName(Expression.Parameter(typeof(int))).Should().Be("_p0");
            nameGenerator.GetParameterName(Expression.Parameter(typeof(int), "x")).Should().Be("x");

            SomeLinqOnlyStub().Should().BeOfType<NotSupportedException>()
                .Which.Message.Should().Be("SomeLinqOnlyStub can only be used in MongoDB LINQ queries executed server-side.");
        }

        [Fact]
        public void ReferenceEqualityComparer_Grouping_and_ReflectionHelper_behave_as_before()
        {
            var comparer = ReferenceEqualityComparer<object>.Instance;
            var item = new object();
            comparer.Equals(item, item).Should().BeTrue();
            comparer.Equals(null, null).Should().BeTrue();
            comparer.Equals(item, null).Should().BeFalse();
            Record.Exception(() => comparer.GetHashCode(item)).Should().BeOfType<InvalidOperationException>();

            var grouping = new Grouping<string, int>(null, new List<int> { 1, 2 });
            grouping.Key.Should().BeNull();
            grouping.Should().Equal(1, 2);
            Record.Exception(() => new Grouping<string, int>("k", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("elements");

            // G22: no caller; annotated, not deleted
            ReflectionHelper.GetCollectionElementType(typeof(int[])).Should().Be(typeof(int));
            ReflectionHelper.GetCollectionElementType(typeof(List<string>)).Should().Be(typeof(string));
            Record.Exception(() => ReflectionHelper.GetCollectionElementType(typeof(int))).Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("enumerableType");
        }

        // ---- Task 2: the reflection infrastructure and the framework method families ----

        // every type declared in the 30 Task 2 files (MethodInfoSet.cs declares the interface and the class)
        private static Type[] Task2Types() => new[]
        {
            typeof(ArrayMethod), typeof(BsonDocumentConstructor), typeof(BsonDocumentMethod), typeof(BsonValueMethod),
            typeof(DateTimeConstructor), typeof(DateTimeMethod), typeof(DictionaryConstructor), typeof(DictionaryMethod),
            typeof(EnumMethod), typeof(HashSetConstructor), typeof(IComparableMethod), typeof(IListMethod), typeof(ISetMethod),
            typeof(KeyValuePairConstructor), typeof(KeyValuePairMethod), typeof(ListConstructor), typeof(ListMethod),
            typeof(MathMethod), typeof(MemoryExtensionsMethod), typeof(IReadOnlyMethodInfoSet), typeof(MethodInfoSet),
            typeof(NullableProperty), typeof(ObjectMethod), typeof(ReflectionInfo), typeof(RegexMethod), typeof(StringMethod),
            typeof(StringProperty), typeof(TupleMethod), typeof(TupleOrValueTupleConstructor), typeof(TupleOrValueTupleMethod),
            typeof(ValueTupleMethod)
        };

        // the nullable reference positions: G1, the reflection members that are null on some target framework (StringMethod's
        // 9 #if NET6_0_OR_GREATER fields and the 5 properties that expose them, MathMethod's 3 `= null` fields assigned under
        // #if NET6_0_OR_GREATER and their properties, MemoryExtensionsMethod's 7 FirstOrDefault lookups, their fields and
        // properties); G22, ReflectionInfo.IndexerSet (GetSetMethod() is null for a get-only indexer; no caller); G4,
        // RegexMethod.IsIsMatchMethod's outs (null on the false path); P3, the constructor predicates whose bodies test
        // constructor != null (a Ruling: the plan expected them non-null)
        private static string[] Task2Nullable() => new[]
        {
            "StringMethod.__containsWithChar", "StringMethod.__containsWithCharAndComparisonType",
            "StringMethod.__containsWithStringAndComparisonType", "StringMethod.__endsWithWithChar", "StringMethod.__startsWithWithChar",
            "StringMethod.__splitWithCharAndOptions", "StringMethod.__splitWithCharAndCountAndOptions",
            "StringMethod.__splitWithStringAndOptions", "StringMethod.__splitWithStringAndCountAndOptions",
            "StringMethod.ContainsWithChar", "StringMethod.ContainsWithCharAndComparisonType", "StringMethod.ContainsWithStringAndComparisonType",
            "StringMethod.EndsWithWithChar", "StringMethod.StartsWithWithChar",
            "MathMethod.__acosh", "MathMethod.__asinh", "MathMethod.__atanh", "MathMethod.Acosh", "MathMethod.Asinh", "MathMethod.Atanh",
            "MemoryExtensionsMethod.__containsWithReadOnlySpanAndValue", "MemoryExtensionsMethod.__containsWithReadOnlySpanAndValueAndComparer",
            "MemoryExtensionsMethod.__containsWithSpanAndValue", "MemoryExtensionsMethod.__sequenceEqualWithReadOnlySpanAndReadOnlySpan",
            "MemoryExtensionsMethod.__sequenceEqualWithReadOnlySpanAndReadOnlySpanAndComparer", "MemoryExtensionsMethod.__sequenceEqualWithSpanAndReadOnlySpan",
            "MemoryExtensionsMethod.__sequenceEqualWithSpanAndReadOnlySpanAndComparer",
            "MemoryExtensionsMethod.ContainsWithReadOnlySpanAndValue", "MemoryExtensionsMethod.ContainsWithReadOnlySpanAndValueAndComparer",
            "MemoryExtensionsMethod.ContainsWithSpanAndValue", "MemoryExtensionsMethod.SequenceEqualWithReadOnlySpanAndReadOnlySpan",
            "MemoryExtensionsMethod.SequenceEqualWithReadOnlySpanAndReadOnlySpanAndComparer", "MemoryExtensionsMethod.SequenceEqualWithSpanAndReadOnlySpan",
            "MemoryExtensionsMethod.SequenceEqualWithSpanAndReadOnlySpanAndComparer",
            "MemoryExtensionsMethod.GetContainsWithReadOnlySpanAndValueMethod()", "MemoryExtensionsMethod.GetContainsWithReadOnlySpanAndValueAndComparerMethod()",
            "MemoryExtensionsMethod.GetContainsWithSpanAndValueMethod()", "MemoryExtensionsMethod.GetSequenceEqualWithReadOnlySpanAndReadOnlySpan()",
            "MemoryExtensionsMethod.GetSequenceEqualWithReadOnlySpanAndReadOnlySpanAndComparer()", "MemoryExtensionsMethod.GetSequenceEqualWithSpanAndReadOnlySpan()",
            "MemoryExtensionsMethod.GetSequenceEqualWithSpanAndReadOnlySpanAndComparer()",
            "ReflectionInfo.IndexerSet()", "ReflectionInfo.ExtractIndexerSetMethodInfoFromLambda()",
            "RegexMethod.IsIsMatchMethod(inputExpression)", "RegexMethod.IsIsMatchMethod(regex)",
            "HashSetConstructor.IsWithCollectionConstructor(constructor)", "KeyValuePairConstructor.IsWithKeyAndValueConstructor(constructor)",
            "ListConstructor.IsWithCollectionConstructor(constructor)", "TupleOrValueTupleConstructor.IsTupleOrValueTupleConstructor(constructor)"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var nullable = Task2Nullable();
            nullable.Should().HaveCount(49).And.OnlyHaveUniqueItems(); // StringMethod 14, MathMethod 6, MemoryExtensionsMethod 21, the rest 8

            var failures = new List<string>();
            var visited = SweepAll(Task2Types(), nullable, failures);

            // G1: the two MethodInfoSet.Create overloads accept sequences with null entries (they filter them out); the only
            // nested nullable positions of the 31 types
            failures.Should().BeEquivalentTo(
                "MethodInfoSet.Create(methods) nested MethodInfo is Nullable",
                "MethodInfoSet.Create(methodSets) nested MethodInfo is Nullable");
            nullable.Should().OnlyContain(key => visited.Contains(key));

            // every reference position per type (independent of the annotations): for the families, the static MethodInfo,
            // ConstructorInfo, PropertyInfo and IReadOnlyMethodInfoSet fields and properties plus the predicates' parameters
            var perType = visited.GroupBy(key => key.Substring(0, key.IndexOf('.'))).ToDictionary(g => g.Key, g => g.Count());
            perType.Should().Equal(new Dictionary<string, int>
            {
                ["ArrayMethod"] = 2, // 1 field + 1 property
                ["BsonDocumentConstructor"] = 4, // 2 + 2
                ["BsonDocumentMethod"] = 6, // 3 + 3
                ["BsonValueMethod"] = 6, // 2 + 2, 2 predicate parameters
                ["DateTimeConstructor"] = 6, // 3 + 3
                ["DateTimeMethod"] = 98, // 49 + 49
                ["DictionaryConstructor"] = 1, // 1 predicate parameter
                ["DictionaryMethod"] = 2, // 2 predicate parameters
                ["EnumMethod"] = 2, // 1 + 1
                ["HashSetConstructor"] = 1,
                ["IComparableMethod"] = 1,
                ["IListMethod"] = 1,
                ["ISetMethod"] = 1,
                ["KeyValuePairConstructor"] = 1,
                ["KeyValuePairMethod"] = 2, // 1 + 1 (the whole file is #if NET6_0_OR_GREATER)
                ["ListConstructor"] = 1,
                ["ListMethod"] = 1,
                ["MathMethod"] = 82, // 36 MethodInfo + 5 set fields, 41 properties
                ["MemoryExtensionsMethod"] = 21, // 7 fields + 7 properties + 7 lookup results
                ["IReadOnlyMethodInfoSet"] = 1, // Contains(method)
                ["MethodInfoSet"] = 11, // 3 Create (parameter, result), _methods, the constructor, Contains, 2 GetEnumerator
                ["NullableProperty"] = 4, // 2 + 2
                ["ObjectMethod"] = 6, // 3 + 3
                ["ReflectionInfo"] = 48, // 8 Constructor, 9 Method, Property, IndexerGet, IndexerSet and 4 extractors, each (lambda, result)
                ["RegexMethod"] = 27, // 9 MethodInfo + 3 set fields, 12 properties, IsIsMatchMethod (expression, 2 outs)
                ["StringMethod"] = 218, // 111 fields, 107 properties
                ["StringProperty"] = 2, // 1 + 1
                ["TupleMethod"] = 18, // 9 + 9
                ["TupleOrValueTupleConstructor"] = 1,
                ["TupleOrValueTupleMethod"] = 2, // 1 + 1
                ["ValueTupleMethod"] = 18 // 9 + 9
            });
            visited.Should().HaveCount(595);
        }

        [Fact]
        public void Task2_pins()
        {
            // G19: the only flow attributes of the 31 types are [NotNullWhen(true)] on RegexMethod.IsIsMatchMethod's outs (G4)
            AllFlowAttributes(Task2Types()).Should().BeEquivalentTo(
                "RegexMethod.IsIsMatchMethod(inputExpression): NotNullWhenAttribute(True)",
                "RegexMethod.IsIsMatchMethod(regex): NotNullWhenAttribute(True)");
            AssertParameters(Methods(typeof(RegexMethod), "IsIsMatchMethod").Single(), "inputExpression", "regex");

            // G1: MethodInfoSet.Create takes sequences of MethodInfo? (the TFM-conditional members go in as null and are
            // filtered out); the set itself, the private Create(HashSet<MethodInfo>), Contains and the enumerator stay non-null
            var creates = Methods(typeof(MethodInfoSet), "Create");
            creates.Should().HaveCount(3);
            var createWithMethods = creates.Single(m => m.GetParameters()[0].Name == "methods");
            Param(createWithMethods, "methods").ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Param(createWithMethods, "methods")).Should().Equal(NullabilityState.Nullable);
            var createWithMethodSets = creates.Single(m => m.GetParameters()[0].Name == "methodSets");
            GenericArgumentStates(Param(createWithMethodSets, "methodSets")).Should().Equal(NullabilityState.NotNull, NullabilityState.Nullable);
            var createWithHashSet = creates.Single(m => m.GetParameters()[0].Name == "hashSet");
            GenericArgumentStates(Param(createWithHashSet, "hashSet")).Should().Equal(NullabilityState.NotNull);
            foreach (var create in creates)
            {
                Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            }

            GenericArgumentStates(Param(typeof(MethodInfoSet).GetConstructors().Single(), "methods")).Should().Equal(NullabilityState.NotNull);
            GenericArgumentStates(Return(Methods(typeof(MethodInfoSet), "GetEnumerator").Single(m => m.ReturnType.IsGenericType))).Should().Equal(NullabilityState.NotNull);

            // G2/G22: ReflectionInfo's extractors return non-null members, except IndexerSet (GetSetMethod())
            foreach (var name in new[] { "Constructor", "Method", "Property", "IndexerGet", "ExtractPropertyInfoFromLambda" })
            {
                foreach (var method in Methods(typeof(ReflectionInfo), name))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"ReflectionInfo.{name}");
                    AssertParameters(method);
                }
            }

            Return(Methods(typeof(ReflectionInfo), "IndexerSet").Single()).ReadState.Should().Be(NullabilityState.Nullable);

            // the predicates whose bodies dereference their argument stay non-null (DictionaryConstructor reads
            // constructor.DeclaringType first; the method predicates read method.IsStatic, method.Name or method.DeclaringType)
            AssertParameters(Methods(typeof(DictionaryConstructor), "IsWithIEnumerableKeyValuePairConstructor").Single());
            AssertParameters(Methods(typeof(BsonValueMethod), "IsGetItemWithIntMethod").Single());
            AssertParameters(Methods(typeof(ListMethod), "IsExistsMethod").Single());
            AssertParameters(Methods(typeof(ISetMethod), "IsSetEqualsMethod").Single());
        }

        [Fact]
        public void Task2_interface_parity()
        {
            // MethodInfoSet copies IReadOnlyMethodInfoSet's shapes; both carry IEnumerable<MethodInfo> with a non-null type
            // argument on their InterfaceImpl rows (position 0 is the interface itself, flag 0 for an InterfaceImpl row)
            AssertInterfaceParity(typeof(MethodInfoSet), typeof(IReadOnlyMethodInfoSet));
            InterfaceImplNullableFlag(typeof(IReadOnlyMethodInfoSet), typeof(IEnumerable<>), 0).Should().Be(0);
            InterfaceImplNullableFlag(typeof(IReadOnlyMethodInfoSet), typeof(IEnumerable<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(MethodInfoSet), typeof(IEnumerable<>), 0).Should().Be(0);
            InterfaceImplNullableFlag(typeof(MethodInfoSet), typeof(IEnumerable<>), 1).Should().Be(1);
        }

        [Fact]
        public void MethodInfoSet_filters_null_members_and_matches_generic_method_definitions()
        {
            var concat = StringMethod.ConcatWith2Strings;
            var set = MethodInfoSet.Create(new MethodInfo[] { null, concat, null });
            set.Should().Equal(concat);
            set.Contains(concat).Should().BeTrue();
            set.Contains(StringMethod.ContainsWithString).Should().BeFalse();

            var select = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.Select));
            var union = MethodInfoSet.Create(new IEnumerable<MethodInfo>[] { set, new MethodInfo[] { null }, new[] { select } });
            union.Should().BeEquivalentTo(new[] { concat, select });
            union.Contains(select.MakeGenericMethod(typeof(int), typeof(string))).Should().BeTrue("a constructed generic method matches its definition");
            MethodInfoSet.Create(new MethodInfo[] { null }).Should().BeEmpty();

            // more than 4 members are held in a HashSet, 4 or fewer in an array: same contents either way
            var many = MethodInfoSet.Create(new[] { MathMethod.Acos, MathMethod.Asin, MathMethod.Atan, MathMethod.Cos, MathMethod.Sin });
            many.Should().HaveCount(5);
            many.Contains(MathMethod.Sin).Should().BeTrue();

            // a non-conditional framework constant is non-null on every target framework (the G1 members are not pinned by value)
            StringMethod.ContainsWithString.Should().NotBeNull();
            MathMethod.TrigonometricMethods.Contains(MathMethod.Acos).Should().BeTrue();
        }

        [Fact]
        public void ReflectionInfo_extracts_the_named_members()
        {
            ReflectionInfo.Constructor(() => new BsonDocument()).Should().BeSameAs(typeof(BsonDocument).GetConstructor(Type.EmptyTypes));
            BsonDocumentConstructor.WithNoParameters.Should().BeSameAs(typeof(BsonDocument).GetConstructor(Type.EmptyTypes));
            ReflectionInfo.Constructor((int year, int month, int day) => new DateTime(year, month, day))
                .Should().BeSameAs(typeof(DateTime).GetConstructor(new[] { typeof(int), typeof(int), typeof(int) }));

            // G15: the n!.Value lambda names Nullable<T>.Value (the generic type definition's property)
            NullableProperty.Value.Should().BeSameAs(typeof(Nullable<>).GetProperty(nameof(Nullable<int>.Value)));
            NullableProperty.HasValue.Should().BeSameAs(typeof(Nullable<>).GetProperty(nameof(Nullable<int>.HasValue)));
            ReflectionInfo.Property((string s) => s.Length).Should().BeSameAs(typeof(string).GetProperty(nameof(string.Length)));

            ReflectionInfo.Method((string s) => s.Trim()).Should().BeSameAs(typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes));
            ReflectionInfo.IndexerGet((List<int> list, int index) => list[index]).Should().BeSameAs(typeof(List<int>).GetMethod("get_Item"));

            // G22: IndexerSet has no caller; it returns the setter, or null for a get-only indexer
            ReflectionInfo.IndexerSet((List<int> list, int index) => list[index]).Should().BeSameAs(typeof(List<int>).GetMethod("set_Item"));
            ReflectionInfo.IndexerSet((string s, int index) => s[index]).Should().BeNull();
        }

        [Fact]
        public void RegexMethod_IsIsMatchMethod_returns_null_outs_on_the_false_path()
        {
            var input = Expression.Parameter(typeof(string), "input");
            var trim = Expression.Call(input, typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes));
            RegexMethod.IsIsMatchMethod(trim, out var inputExpression, out var regex).Should().BeFalse();
            inputExpression.Should().BeNull();
            regex.Should().BeNull();

            var staticIsMatch = Expression.Call(RegexMethod.StaticIsMatch, input, Expression.Constant("^a"));
            RegexMethod.IsIsMatchMethod(staticIsMatch, out inputExpression, out regex).Should().BeTrue();
            inputExpression.Should().BeSameAs(input);
            regex.ToString().Should().Be("^a");

            var withOptions = Expression.Call(RegexMethod.StaticIsMatchWithOptions, input, Expression.Constant("^a"), Expression.Constant(RegexOptions.IgnoreCase));
            RegexMethod.IsIsMatchMethod(withOptions, out inputExpression, out regex).Should().BeTrue();
            regex.Options.Should().Be(RegexOptions.IgnoreCase);

            var pattern = Expression.Parameter(typeof(string), "pattern");
            RegexMethod.IsIsMatchMethod(Expression.Call(RegexMethod.StaticIsMatch, input, pattern), out inputExpression, out regex).Should().BeFalse();
            inputExpression.Should().BeNull("the false path resets the input assigned before the pattern test");
            regex.Should().BeNull();
            var options = Expression.Parameter(typeof(RegexOptions), "options");
            RegexMethod.IsIsMatchMethod(Expression.Call(RegexMethod.StaticIsMatchWithOptions, input, Expression.Constant("^a"), options), out inputExpression, out regex).Should().BeFalse();
            regex.Should().BeNull();

            var instanceIsMatch = Expression.Call(Expression.Constant(new Regex("^b")), RegexMethod.IsMatch, input);
            RegexMethod.IsIsMatchMethod(instanceIsMatch, out inputExpression, out regex).Should().BeTrue();
            regex.ToString().Should().Be("^b");
            var regexParameter = Expression.Parameter(typeof(Regex), "r");
            RegexMethod.IsIsMatchMethod(Expression.Call(regexParameter, RegexMethod.IsMatch, input), out inputExpression, out regex).Should().BeFalse();

            // the two hybrid exceptions, unchanged: a null Regex constant is handed out on the true path (both callers then
            // throw ArgumentNullException from the BsonRegularExpression constructor), and a null pattern constant throws
            // ArgumentNullException from the Regex constructor
            var nullRegex = Expression.Call(Expression.Constant(null, typeof(Regex)), RegexMethod.IsMatch, input);
            RegexMethod.IsIsMatchMethod(nullRegex, out inputExpression, out regex).Should().BeTrue();
            regex.Should().BeNull();
            var nullPattern = Expression.Call(RegexMethod.StaticIsMatch, input, Expression.Constant(null, typeof(string)));
            Record.Exception(() => RegexMethod.IsIsMatchMethod(nullPattern, out _, out _)).Should().BeOfType<ArgumentNullException>();
        }

        [Fact]
        public void Framework_predicates_accept_null_constructors_and_match_their_members()
        {
            // P3: the constructor predicates that test constructor != null (the nullable NewExpression.Constructor)
            HashSetConstructor.IsWithCollectionConstructor(null).Should().BeFalse();
            ListConstructor.IsWithCollectionConstructor(null).Should().BeFalse();
            KeyValuePairConstructor.IsWithKeyAndValueConstructor(null).Should().BeFalse();
            TupleOrValueTupleConstructor.IsTupleOrValueTupleConstructor(null).Should().BeFalse();
            HashSetConstructor.IsWithCollectionConstructor(typeof(HashSet<int>).GetConstructor(new[] { typeof(IEnumerable<int>) })).Should().BeTrue();
            ListConstructor.IsWithCollectionConstructor(typeof(List<int>).GetConstructor(new[] { typeof(IEnumerable<int>) })).Should().BeTrue();
            ListConstructor.IsWithCollectionConstructor(typeof(List<int>).GetConstructor(Type.EmptyTypes)).Should().BeFalse();
            KeyValuePairConstructor.IsWithKeyAndValueConstructor(typeof(KeyValuePair<int, string>).GetConstructor(new[] { typeof(int), typeof(string) })).Should().BeTrue();
            TupleOrValueTupleConstructor.IsTupleOrValueTupleConstructor(typeof(Tuple<int, string>).GetConstructor(new[] { typeof(int), typeof(string) })).Should().BeTrue();
            TupleOrValueTupleConstructor.IsTupleOrValueTupleConstructor(typeof(List<int>).GetConstructor(Type.EmptyTypes)).Should().BeFalse();
            DictionaryConstructor.IsWithIEnumerableKeyValuePairConstructor(typeof(Dictionary<string, int>).GetConstructor(new[] { typeof(IEnumerable<KeyValuePair<string, int>>) })).Should().BeTrue();
            DictionaryConstructor.IsWithIEnumerableKeyValuePairConstructor(typeof(Dictionary<string, int>).GetConstructor(Type.EmptyTypes)).Should().BeFalse();

            // G2b: the method predicates read the declaring type of the methods a C# expression tree calls
            var trim = typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes);
            var isNullOrEmpty = typeof(string).GetMethod(nameof(string.IsNullOrEmpty));
            BsonValueMethod.IsGetItemWithIntMethod(BsonValueMethod.GetItemWithInt).Should().BeTrue();
            BsonValueMethod.IsGetItemWithIntMethod(typeof(BsonDocument).GetMethod("get_Item", new[] { typeof(int) })).Should().BeTrue("BsonDocument is a BsonValue subclass");
            BsonValueMethod.IsGetItemWithStringMethod(BsonValueMethod.GetItemWithString).Should().BeTrue();
            BsonValueMethod.IsGetItemWithIntMethod(trim).Should().BeFalse();
            DictionaryMethod.IsContainsKeyMethod(typeof(Dictionary<string, int>).GetMethod("ContainsKey")).Should().BeTrue();
            DictionaryMethod.IsGetItemWithKeyMethod(typeof(Dictionary<string, int>).GetMethod("get_Item")).Should().BeTrue();
            DictionaryMethod.IsContainsKeyMethod(isNullOrEmpty).Should().BeFalse();
            IListMethod.IsGetItemWithIntMethod(typeof(List<int>).GetMethod("get_Item")).Should().BeTrue();
            IListMethod.IsGetItemWithIntMethod(isNullOrEmpty).Should().BeFalse();
            ISetMethod.IsSetEqualsMethod(typeof(HashSet<int>).GetMethod("SetEquals")).Should().BeTrue();
            ISetMethod.IsSetEqualsMethod(trim).Should().BeFalse();
            ListMethod.IsExistsMethod(typeof(List<int>).GetMethod("Exists")).Should().BeTrue();
            ListMethod.IsExistsMethod(trim).Should().BeFalse();
            IComparableMethod.IsCompareToMethod(typeof(int).GetMethod("CompareTo", new[] { typeof(int) })).Should().BeTrue();
            IComparableMethod.IsCompareToMethod(typeof(IComparable<string>).GetMethod("CompareTo")).Should().BeTrue();
            IComparableMethod.IsCompareToMethod(trim).Should().BeFalse();
        }

        // ---- Task 3: the LINQ and driver method families and the Misc serialization, projection and symbol helpers ----

        // every type declared in the 22 Task 3 files (one type per file)
        private static Type[] Task3Types() => new[]
        {
            typeof(EnumerableMethod), typeof(EnumerableOrQueryableMethod), typeof(EnumerableProperty), typeof(LinqExtensionsMethod),
            typeof(MongoDBMathMethod), typeof(MongoEnumerableMethod), typeof(MongoQueryableMethod), typeof(MqlMethod),
            typeof(NullableDateTimeMethod), typeof(QueryableMethod), typeof(WindowMethod), typeof(ArraySerializerHelper),
            typeof(ClientSideProjectionHelper), typeof(ConvertHelper), typeof(DocumentSerializerHelper), typeof(IBsonSerializerExtensions),
            typeof(MemberSerializationInfo), typeof(NestedAsQueryableHelper), typeof(ProjectionHelper), typeof(SerializationHelper),
            typeof(Symbol), typeof(SymbolTable)
        };

        // the nullable reference positions: G1, the reflection members that are null on some target framework
        // (EnumerableMethod.TakeLast and QueryableMethod.TakeLast are assigned under #if NET6_0_OR_GREATER,
        // EnumerableMethod.ReverseWithArray and QueryableMethod.LeftJoin are SingleOrDefault/FirstOrDefault lookups of methods
        // only newer target frameworks have), their fields and GetReverseWithArrayMethodInfo; G4, the bool-plus-out helpers
        // ([NotNullWhen(true)] out T?; the outs are null on the false path): EnumerableMethod.IsContainsMethod/IsToArrayMethod,
        // ConvertHelper.IsNullableNumericOrCharConversion, DocumentSerializerHelper.AreMembersRepresentedAsFields,
        // IBsonSerializerExtensions.IsKeyValuePairSerializer and SymbolTable.TryGetSymbol; G9, MemberSerializationInfo's
        // one-of fields and ElementPath (null for a named member); G11, SerializationHelper.SerializeValue's value (the
        // ConstantExpression overload passes a null constant through)
        private static string[] Task3Nullable() => new[]
        {
            "EnumerableMethod.__reverseWithArray", "EnumerableMethod.__takeLast", "EnumerableMethod.ReverseWithArray", "EnumerableMethod.TakeLast",
            "EnumerableMethod.GetReverseWithArrayMethodInfo()",
            "EnumerableMethod.IsContainsMethod(sourceExpression)", "EnumerableMethod.IsContainsMethod(valueExpression)",
            "EnumerableMethod.IsToArrayMethod(sourceExpression)",
            "QueryableMethod.__leftJoin", "QueryableMethod.__takeLast", "QueryableMethod.LeftJoin", "QueryableMethod.TakeLast",
            "ConvertHelper.IsNullableNumericOrCharConversion(sourceUnderlyingType)", "ConvertHelper.IsNullableNumericOrCharConversion(targetUnderlyingType)",
            "DocumentSerializerHelper.AreMembersRepresentedAsFields(documentSerializer)",
            "IBsonSerializerExtensions.IsKeyValuePairSerializer(keyElementName)", "IBsonSerializerExtensions.IsKeyValuePairSerializer(valueElementName)",
            "IBsonSerializerExtensions.IsKeyValuePairSerializer(keySerializer)", "IBsonSerializerExtensions.IsKeyValuePairSerializer(valueSerializer)",
            "MemberSerializationInfo._elementName", "MemberSerializationInfo._elementPath", "MemberSerializationInfo.ElementPath",
            "SerializationHelper.SerializeValue(value)",
            "SymbolTable.TryGetSymbol(symbol)"
        };

        [Fact]
        public void Task3_reflection_sweep()
        {
            var nullable = Task3Nullable();
            nullable.Should().HaveCount(24).And.OnlyHaveUniqueItems(); // EnumerableMethod 8, QueryableMethod 4, IBsonSerializerExtensions 4, MemberSerializationInfo 3, the rest 5

            var failures = new List<string>();
            var visited = SweepAll(Task3Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));

            // every reference position per type (independent of the annotations): for the families, the static MethodInfo and
            // IReadOnlyMethodInfoSet fields and properties plus the helpers' parameters and results
            var perType = visited.GroupBy(key => key.Substring(0, key.IndexOf('.'))).ToDictionary(g => g.Key, g => g.Count());
            perType.Should().Equal(new Dictionary<string, int>
            {
                ["EnumerableMethod"] = 364, // 176 fields + 176 properties, IsContainsMethod 1 + 3, IsToArrayMethod 2, MakeSelect 3, MakeWhere 2, GetReverseWithArrayMethodInfo 1
                ["EnumerableOrQueryableMethod"] = 191, // 98 set fields + 93 properties
                ["EnumerableProperty"] = 1, // IsCountProperty(expression) (the local function is compiler-generated)
                ["LinqExtensionsMethod"] = 2, // 1 + 1
                ["MongoDBMathMethod"] = 4, // 2 + 2
                ["MongoEnumerableMethod"] = 180, // 90 + 90
                ["MongoQueryableMethod"] = 354, // 177 + 177
                ["MqlMethod"] = 56, // 28 + 28
                ["NullableDateTimeMethod"] = 2, // 1 + 1
                ["QueryableMethod"] = 265, // 130 + 130, MakeSelect 3, MakeWhere 2
                ["WindowMethod"] = 308, // 154 + 154
                ["ArraySerializerHelper"] = 7, // CreateSerializer 2, GetItemSerializer 2 + 3
                ["ClientSideProjectionHelper"] = 9, // the three ThrowIfClientSideProjection overloads 3 + 4 + 2
                ["ConvertHelper"] = 20, // __wideningConverts, CreateWiderSerializer 3, IsNullableNumericOrCharConversion 4, IsNumericOrCharConversion 2, IsWideningConvert 2, the three RemoveConvertTo* 6, RemoveWideningConvert 2
                ["DocumentSerializerHelper"] = 6, // AreMembersRepresentedAsFields 2, GetMemberSerializationInfo 4
                ["IBsonSerializerExtensions"] = 22, // CanBeAssignedTo 2, GetItemSerializer 2 + 2 + 4, GetMatchingMemberSerializationInfosForConstructorParameters 4, HasNumericRepresentation 1, IsKeyValuePairSerializer 5, GetValueSerializerIfWrapped 2
                ["MemberSerializationInfo"] = 10, // 3 fields, 3 properties, 2 constructors x 2
                ["NestedAsQueryableHelper"] = 4, // 2 + 2
                ["ProjectionHelper"] = 11, // 8 methods' TranslatedExpression/AstGetFieldExpression parameters, CreateGetFieldChainWithSafeFieldNamesProjection's serializer, QuoteIfNecessary 2 (the value-tuple results are value types)
                ["SerializationHelper"] = 44, // 18 methods
                ["Symbol"] = 15, // 4 reference fields, 5 reference properties, the constructor 4, AsNotCurrent 1, ToString 1
                ["SymbolTable"] = 11 // _symbols, 2 constructors, Symbols, ToString, TryGetSymbol 2, WithSymbol 2, WithSymbols 2
            });
            visited.Should().HaveCount(1886);
        }

        [Fact]
        public void Task3_pins()
        {
            // G19: the only flow attributes of the 22 types are [NotNullWhen(true)] on the 11 G4 outs
            AllFlowAttributes(Task3Types()).Should().BeEquivalentTo(
                "EnumerableMethod.IsContainsMethod(sourceExpression): NotNullWhenAttribute(True)",
                "EnumerableMethod.IsContainsMethod(valueExpression): NotNullWhenAttribute(True)",
                "EnumerableMethod.IsToArrayMethod(sourceExpression): NotNullWhenAttribute(True)",
                "ConvertHelper.IsNullableNumericOrCharConversion(sourceUnderlyingType): NotNullWhenAttribute(True)",
                "ConvertHelper.IsNullableNumericOrCharConversion(targetUnderlyingType): NotNullWhenAttribute(True)",
                "DocumentSerializerHelper.AreMembersRepresentedAsFields(documentSerializer): NotNullWhenAttribute(True)",
                "IBsonSerializerExtensions.IsKeyValuePairSerializer(keyElementName): NotNullWhenAttribute(True)",
                "IBsonSerializerExtensions.IsKeyValuePairSerializer(valueElementName): NotNullWhenAttribute(True)",
                "IBsonSerializerExtensions.IsKeyValuePairSerializer(keySerializer): NotNullWhenAttribute(True)",
                "IBsonSerializerExtensions.IsKeyValuePairSerializer(valueSerializer): NotNullWhenAttribute(True)",
                "SymbolTable.TryGetSymbol(symbol): NotNullWhenAttribute(True)");

            // G1: the TFM-conditional members are declared nullable (their values are TFM-specific and not pinned)
            Property(typeof(EnumerableMethod), "TakeLast").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(EnumerableMethod), "ReverseWithArray").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(QueryableMethod), "TakeLast").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(QueryableMethod), "LeftJoin").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(EnumerableMethod), "Contains").ReadState.Should().Be(NullabilityState.NotNull);

            // none of the 22 types implements an interface (no parity to pin)
            Task3Types().SelectMany(t => t.GetInterfaces()).Should().BeEmpty();

            // G11: SerializeValue(serializer, value) accepts a null value; SerializeValues keeps a non-null sequence (row 80:
            // the foreach throws for null); the ConstantExpression overload is non-null throughout
            var serializeValue = Methods(typeof(SerializationHelper), "SerializeValue");
            serializeValue.Should().HaveCount(2);
            AssertParameters(serializeValue.Single(m => m.GetParameters().Length == 2), "value");
            AssertParameters(serializeValue.Single(m => m.GetParameters().Length == 3));
            AssertParameters(Methods(typeof(SerializationHelper), "SerializeValues").Single());

            // G14 (a T3 Ruling): the private local function that matches a constructor parameter receives ParameterInfo.Name,
            // which is string? on net6.0+ (null only for a compiler-synthesized parameter); its body only compares it
            var matching = LocalFunction(typeof(IBsonSerializerExtensions), "GetMatchingMemberSerializationInfo");
            Param(matching, "constructorParameterName").ReadState.Should().Be(NullabilityState.Nullable);
            Param(matching, "documentSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Return(matching).ReadState.Should().Be(NullabilityState.NotNull);

            // G9: ElementName stays non-null (it throws for a path info), ElementPath is nullable, both constructors non-null
            Property(typeof(MemberSerializationInfo), "ElementName").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(MemberSerializationInfo), "Serializer").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var constructor in typeof(MemberSerializationInfo).GetConstructors())
            {
                AssertParameters(constructor);
            }

            // G14: Symbol and SymbolTable are non-null throughout apart from TryGetSymbol's out
            foreach (var constructor in typeof(Symbol).GetConstructors().Concat(typeof(SymbolTable).GetConstructors()))
            {
                AssertParameters(constructor);
            }

            AssertParameters(Methods(typeof(SymbolTable), "TryGetSymbol").Single(), "symbol");
        }

        private sealed class DocumentWithInternalCount
        {
            internal int Count { get; set; }
        }

        [Fact]
        public void Misc_serialization_helpers_hand_out_null_outs_on_the_false_path()
        {
            // G9
            var path = new MemberSerializationInfo(new[] { "a", "b" }, StringSerializer.Instance);
            Record.Exception(() => path.ElementName).Should().BeOfType<InvalidOperationException>();
            path.ElementPath.Should().Equal("a", "b");
            var named = new MemberSerializationInfo("a", StringSerializer.Instance);
            named.ElementName.Should().Be("a");
            named.ElementPath.Should().BeNull();
            Record.Exception(() => new MemberSerializationInfo((string)null, StringSerializer.Instance)).Should().BeOfType<ArgumentNullException>();

            // G11
            SerializationHelper.SerializeValue(StringSerializer.Instance, null).Should().BeSameAs(BsonNull.Value);
            SerializationHelper.SerializeValue(StringSerializer.Instance, Expression.Constant(null, typeof(string)), Expression.Constant(1)).Should().BeSameAs(BsonNull.Value);
            SerializationHelper.SerializeValues(Int32Serializer.Instance, new[] { 1, 2 }).ToString().Should().Be("[1, 2]");
            Record.Exception(() => SerializationHelper.SerializeValues(Int32Serializer.Instance, null)).Should().BeOfType<NullReferenceException>();

            // G4/G10: AreMembersRepresentedAsFields and the named member info read through its ElementName! hybrid
            DocumentSerializerHelper.AreMembersRepresentedAsFields(Int32Serializer.Instance, out var documentSerializer).Should().BeFalse();
            documentSerializer.Should().BeNull();
            DocumentSerializerHelper.AreMembersRepresentedAsFields(BsonDocumentSerializer.Instance, out documentSerializer).Should().BeTrue();
            documentSerializer.Should().BeSameAs(BsonDocumentSerializer.Instance);
            var memberInfo = DocumentSerializerHelper.GetMemberSerializationInfo(Expression.Constant(1), BsonDocumentSerializer.Instance, "a");
            memberInfo.ElementName.Should().Be("a");
            memberInfo.ElementPath.Should().BeNull();
            Record.Exception(() => DocumentSerializerHelper.GetMemberSerializationInfo(Expression.Constant(1), Int32Serializer.Instance, "a")).Should().BeOfType<ExpressionNotSupportedException>();

            // G4/G10: IsKeyValuePairSerializer (the KeyValuePairSerializer member infos are named "k" and "v")
            IBsonSerializer keyValuePairSerializer = new KeyValuePairSerializer<string, int>(BsonType.Document);
            keyValuePairSerializer.IsKeyValuePairSerializer(out var keyElementName, out var valueElementName, out var keySerializer, out var valueSerializer).Should().BeTrue();
            keyElementName.Should().Be("k");
            valueElementName.Should().Be("v");
            keySerializer.ValueType.Should().Be(typeof(string));
            valueSerializer.ValueType.Should().Be(typeof(int));
            ((IBsonSerializer)Int32Serializer.Instance).IsKeyValuePairSerializer(out keyElementName, out valueElementName, out keySerializer, out valueSerializer).Should().BeFalse();
            keyElementName.Should().BeNull();
            valueElementName.Should().BeNull();
            keySerializer.Should().BeNull();
            valueSerializer.Should().BeNull();

            // G4: ConvertHelper.IsNullableNumericOrCharConversion
            ConvertHelper.IsNullableNumericOrCharConversion(typeof(int?), typeof(long?), out var sourceUnderlyingType, out var targetUnderlyingType).Should().BeTrue();
            sourceUnderlyingType.Should().Be(typeof(int));
            targetUnderlyingType.Should().Be(typeof(long));
            ConvertHelper.IsNullableNumericOrCharConversion(typeof(int), typeof(long), out sourceUnderlyingType, out targetUnderlyingType).Should().BeFalse();
            sourceUnderlyingType.Should().BeNull();
            targetUnderlyingType.Should().BeNull();

            // G4/G14: SymbolTable.TryGetSymbol
            var parameter = Expression.Parameter(typeof(int), "x");
            new SymbolTable().TryGetSymbol(parameter, out var symbol).Should().BeFalse();
            symbol.Should().BeNull();
            var xSymbol = new Symbol(parameter, "x", MongoDB.Driver.Linq.Linq3Implementation.Ast.Expressions.AstExpression.Var("x"), Int32Serializer.Instance, isCurrent: false);
            new SymbolTable(xSymbol).TryGetSymbol(parameter, out symbol).Should().BeTrue();
            symbol.Should().BeSameAs(xSymbol);

            // G2a: ArraySerializerHelper.CreateSerializer builds a closed ArraySerializer<T>
            var arraySerializer = ArraySerializerHelper.CreateSerializer(Int32Serializer.Instance);
            arraySerializer.Should().BeOfType<ArraySerializer<int>>();
            ArraySerializerHelper.GetItemSerializer(arraySerializer).Should().BeSameAs(Int32Serializer.Instance);
        }

        [Fact]
        public void LINQ_method_families_keep_their_dispatch_constants()
        {
            // G4/G2f: IsContainsMethod and IsToArrayMethod hand out null outs on the false path and the instance-call Object on
            // the true path
            var list = Expression.Parameter(typeof(List<int>), "list");
            var trim = Expression.Call(Expression.Parameter(typeof(string), "s"), typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes));
            EnumerableMethod.IsContainsMethod(trim, out var sourceExpression, out var valueExpression).Should().BeFalse();
            sourceExpression.Should().BeNull();
            valueExpression.Should().BeNull();
            var one = Expression.Constant(1);
            var instanceContains = Expression.Call(list, typeof(List<int>).GetMethod(nameof(List<int>.Contains)), one);
            EnumerableMethod.IsContainsMethod(instanceContains, out sourceExpression, out valueExpression).Should().BeTrue();
            sourceExpression.Should().BeSameAs(list);
            valueExpression.Should().BeSameAs(one);
            var staticContains = Expression.Call(EnumerableMethod.Contains.MakeGenericMethod(typeof(int)), list, one);
            EnumerableMethod.IsContainsMethod(staticContains, out sourceExpression, out valueExpression).Should().BeTrue();
            sourceExpression.Should().BeSameAs(list);

            EnumerableMethod.IsToArrayMethod(trim, out sourceExpression).Should().BeFalse();
            sourceExpression.Should().BeNull();
            var toArray = Expression.Call(list, typeof(List<int>).GetMethod(nameof(List<int>.ToArray)));
            EnumerableMethod.IsToArrayMethod(toArray, out sourceExpression).Should().BeTrue();
            sourceExpression.Should().BeSameAs(list);

            // G2: EnumerableProperty.IsCountProperty reads the getter of a Count property; the hybrid exception, unchanged:
            // an int Count property with a non-public getter throws NullReferenceException
            EnumerableProperty.IsCountProperty(Expression.Property(list, nameof(List<int>.Count))).Should().BeTrue();
            EnumerableProperty.IsCountProperty(Expression.Property(Expression.Parameter(typeof(string), "s"), nameof(string.Length))).Should().BeFalse();
            var internalCount = Expression.Property(Expression.Parameter(typeof(DocumentWithInternalCount), "d"), "Count");
            Record.Exception(() => EnumerableProperty.IsCountProperty(internalCount)).Should().BeOfType<NullReferenceException>();

            // G1: the overload sets filter the TFM-conditional members out (their declared states are pinned in Task3_pins)
            EnumerableOrQueryableMethod.TakeLastOverloads.Should().NotContainNulls();
            EnumerableOrQueryableMethod.ReverseOverloads.Should().NotContainNulls();

            // G15: the lambdas whose parameter types follow the 1n Densify/LeftJoin shapes still name the same methods
            MongoQueryableMethod.DensifyWithArrayPartitionByFields.Should().BeSameAs(
                typeof(MongoQueryable).GetMethods().Single(m => m.Name == nameof(MongoQueryable.Densify) && m.GetParameters()[3].ParameterType.IsArray));
            MongoQueryableMethod.LeftJoin.Should().BeSameAs(typeof(MongoQueryable).GetMethods().Single(m => m.Name == nameof(MongoQueryable.LeftJoin)));
            MongoQueryableMethod.LeftJoin.IsGenericMethodDefinition.Should().BeTrue();
        }

        // ---- Task 4: the Serializers ----

        // every type declared in the 30 Task 4 files (generic types as their definitions; the private IOrderedEnumerableWrapper
        // nested in IOrderedEnumerableSerializer<TItem> included)
        private static Type[] Task4Types() => new[]
        {
            typeof(L3S.IConvertEnumToIntegralTypeSerializer), typeof(L3S.ConvertEnumToIntegralTypeSerializer<,,>), typeof(L3S.ConvertEnumToIntegralTypeSerializer),
            typeof(L3S.IConvertIntegralTypeToEnumSerializer), typeof(L3S.ConvertIntegralTypeToEnumSerializer<,,>), typeof(L3S.ConvertIntegralTypeToEnumSerializer),
            typeof(L3S.DictionaryKeyCollectionSerializer), typeof(L3S.DictionaryKeyCollectionSerializer<,>),
            typeof(L3S.DictionarySerializer), typeof(L3S.DictionarySerializer<,>),
            typeof(L3S.DictionaryValueCollectionSerializer), typeof(L3S.DictionaryValueCollectionSerializer<,>),
            typeof(L3S.HashSetSerializer), typeof(L3S.HashSetSerializer<>),
            typeof(L3S.ICollectionSerializer), typeof(L3S.ICollectionSerializer<>),
            typeof(L3S.IEnumerableOrIQueryableSerializer),
            typeof(L3S.IEnumerableSerializer<>), typeof(L3S.IEnumerableSerializer),
            typeof(L3S.IEnumerableSerializerBase<,>),
            typeof(L3S.IGroupingSerializer<,>), typeof(L3S.IGroupingSerializer),
            typeof(L3S.IOrderedEnumerableOrIOrderedQueryableSerializer),
            typeof(L3S.IOrderedEnumerableSerializer<>), Nested(typeof(L3S.IOrderedEnumerableSerializer<>), "IOrderedEnumerableWrapper"), typeof(L3S.IOrderedEnumerableSerializer),
            typeof(L3S.IOrderedQueryableSerializer<>), typeof(L3S.IOrderedQueryableSerializer),
            typeof(L3S.IQueryableSerializer<>), typeof(L3S.IQueryableSerializer),
            typeof(L3S.ISetWindowFieldsPartitionSerializer), typeof(L3S.ISetWindowFieldsPartitionSerializer<>),
            typeof(L3S.IWrappedEnumerableSerializer),
            typeof(L3S.IgnoreNodeSerializer), typeof(L3S.IgnoreNodeSerializer<>),
            typeof(L3S.IgnoreSubtreeSerializer), typeof(L3S.IIgnoreSubtreeSerializer), typeof(L3S.IgnoreSubtreeSerializer<>),
            typeof(L3S.KeyValuePairWrappedValueSerializer), typeof(L3S.KeyValuePairWrappedValueSerializer<,>),
            typeof(L3S.ListSerializer), typeof(L3S.ListSerializer<>),
            typeof(L3S.INestedAsOrderedQueryableSerializer), typeof(L3S.NestedAsOrderedQueryableSerializer<>), typeof(L3S.NestedAsOrderedQueryableSerializer),
            typeof(L3S.INestedAsQueryableSerializer), typeof(L3S.NestedAsQueryableSerializer<>), typeof(L3S.NestedAsQueryableSerializer),
            typeof(L3S.NumericConversionSerializer), typeof(L3S.NumericConversionSerializer<,>),
            typeof(L3S.IPolymorphicArraySerializer), typeof(L3S.PolymorphicArraySerializer), typeof(L3S.PolymorphicArraySerializer<>),
            typeof(L3S.StandardSerializers),
            typeof(L3S.TupleOrValueTupleSerializer),
            typeof(L3S.UnknowableSerializer), typeof(L3S.IUnknowableSerializer), typeof(L3S.UnknowableSerializer<>),
            typeof(L3S.UpcastingSerializer), typeof(L3S.UpcastingSerializer<,>),
            typeof(L3S.IWrappedValueSerializer), typeof(L3S.WrappedValueSerializer<>), typeof(L3S.WrappedValueSerializer)
        };

        private static readonly string[] __task4SignatureKeyed = { "ISetWindowFieldsPartitionSerializer`1.Serialize" };

        // the nullable reference positions: Equals(object? obj) on the 7 overrides (the annotated IBsonSerializer shape); the
        // [NotNullWhen(true)] out BsonSerializationInfo? copied from IBsonArraySerializer/IBsonDocumentSerializer by the 9
        // TryGet*SerializationInfo implementations (null on IGroupingSerializer's false path, forwarded by UpcastingSerializer)
        // and StandardSerializers.TryGetSerializer's out (G4); AddItem(object accumulator, object? item) (BSON null items reach
        // it); the BCL IOrderedEnumerable<T>.CreateOrderedEnumerable comparer; ISetWindowFieldsPartitionSerializer's untyped
        // IBsonSerializer.Serialize(object? value) and explicit object? IBsonSerializer.Deserialize
        private static string[] Task4Nullable() => new[]
        {
            "ConvertEnumToIntegralTypeSerializer`3.Equals(obj)", "ConvertIntegralTypeToEnumSerializer`3.Equals(obj)", "IEnumerableSerializerBase`2.Equals(obj)",
            "IGroupingSerializer`2.Equals(obj)", "ISetWindowFieldsPartitionSerializer`1.Equals(obj)", "UpcastingSerializer`2.Equals(obj)", "WrappedValueSerializer`1.Equals(obj)",
            "DictionaryValueCollectionSerializer`2.TryGetItemSerializationInfo(serializationInfo)",
            "IEnumerableSerializerBase`2.TryGetItemSerializationInfo(serializationInfo)",
            "IGroupingSerializer`2.TryGetItemSerializationInfo(serializationInfo)", "IGroupingSerializer`2.TryGetMemberSerializationInfo(serializationInfo)",
            "ISetWindowFieldsPartitionSerializer`1.TryGetItemSerializationInfo(itemSerializationInfo)",
            "UpcastingSerializer`2.TryGetItemSerializationInfo(serializationInfo)", "UpcastingSerializer`2.TryGetMemberSerializationInfo(serializationInfo)",
            "WrappedValueSerializer`1.TryGetItemSerializationInfo(serializationInfo)", "WrappedValueSerializer`1.TryGetMemberSerializationInfo(serializationInfo)",
            "StandardSerializers.TryGetSerializer(serializer)",
            "DictionaryKeyCollectionSerializer`2.AddItem(item)", "ICollectionSerializer`1.AddItem(item)",
            "IOrderedEnumerableWrapper.CreateOrderedEnumerable(comparer)",
            "ISetWindowFieldsPartitionSerializer`1.Serialize[BsonSerializationContext,BsonSerializationArgs,Object](value)",
            "ISetWindowFieldsPartitionSerializer`1.MongoDB.Bson.Serialization.IBsonSerializer.Deserialize()"
        };

        [Fact]
        public void Task4_reflection_sweep()
        {
            var nullable = Task4Nullable();
            nullable.Should().HaveCount(22).And.OnlyHaveUniqueItems(); // Equals 7, TryGet* outs 10, AddItem 2, the rest 3

            var failures = new List<string>();
            var visited = SweepAll(Task4Types(), nullable, failures, signatureKeyed: __task4SignatureKeyed);

            // the only nested nullable position of the 63 types: DictionaryValueCollectionSerializer holds its DictionarySerializer
            // as the IBsonSerializer<Dictionary<TKey, TValue>?> it is (a BSON null dictionary deserializes to null, R2)
            failures.Should().BeEquivalentTo("DictionaryValueCollectionSerializer`2._dictionarySerializer nested Dictionary`2 is Nullable");
            nullable.Should().OnlyContain(key => visited.Contains(key));

            // every reference position per type (independent of the annotations): fields, properties, the parameters and results
            // of the methods and constructors (bare type parameters and value types are skipped; an explicit interface property is
            // visited as a property and through its accessor)
            var perType = visited.GroupBy(key => key.Substring(0, key.IndexOf('.'))).ToDictionary(g => g.Key, g => g.Count());
            perType.Should().Equal(new Dictionary<string, int>
            {
                ["IConvertEnumToIntegralTypeSerializer"] = 1, // IntegralTypeSerializer
                ["ConvertEnumToIntegralTypeSerializer`3"] = 8, // 2 properties, the field, the explicit accessor, Deserialize(context), Equals(obj), Serialize(context), the constructor
                ["ConvertEnumToIntegralTypeSerializer"] = 3, // Create (result, enumType, integralTypeSerializer)
                ["IConvertIntegralTypeToEnumSerializer"] = 1,
                ["ConvertIntegralTypeToEnumSerializer`3"] = 8,
                ["ConvertIntegralTypeToEnumSerializer"] = 3,
                ["DictionaryKeyCollectionSerializer"] = 3, // Create (result, keySerializer, valueSerializer)
                ["DictionaryKeyCollectionSerializer`2"] = 8, // AddItem 2, CreateAccumulator, EnumerateItemsInSerializationOrder 2, FinalizeResult 2, the constructor
                ["DictionarySerializer"] = 3, // Create (result, keySerializer, valueSerializer; the representation is an enum)
                ["DictionarySerializer`2"] = 5, // the constructor's 2 serializers, CreateAccumulator, FinalizeAccumulator 2
                ["DictionaryValueCollectionSerializer"] = 3,
                ["DictionaryValueCollectionSerializer`2"] = 7, // 2 fields, Deserialize 2, TryGetItemSerializationInfo, the constructor 2
                ["HashSetSerializer"] = 2, // Create (result, itemSerializer)
                ["HashSetSerializer`1"] = 4, // CreateAccumulator, FinalizeResult 2, the constructor
                ["ICollectionSerializer"] = 2,
                ["ICollectionSerializer`1"] = 8,
                ["IEnumerableOrIQueryableSerializer"] = 3, // Create (result, enumerableOrQueryableType, itemSerializer)
                ["IEnumerableSerializer`1"] = 3, // CreateDeserializedValue 2, the constructor
                ["IEnumerableSerializer"] = 2,
                ["IEnumerableSerializerBase`2"] = 7, // the field, Deserialize(context), Equals(obj), Serialize(context), TryGetItemSerializationInfo, CreateDeserializedValue(items), the constructor
                ["IGroupingSerializer`2"] = 14, // 2 properties, 2 fields, Deserialize 2, Equals, Serialize 2, TryGetItemSerializationInfo, TryGetMemberSerializationInfo 2, the constructor 2
                ["IGroupingSerializer"] = 6, // the two Create overloads (result, 2 serializers)
                ["IOrderedEnumerableOrIOrderedQueryableSerializer"] = 3,
                ["IOrderedEnumerableSerializer`1"] = 3,
                ["IOrderedEnumerableWrapper"] = 7, // _items, CreateOrderedEnumerable 3, the 2 GetEnumerator results, the constructor
                ["IOrderedEnumerableSerializer"] = 2,
                ["IOrderedQueryableSerializer`1"] = 3,
                ["IOrderedQueryableSerializer"] = 2,
                ["IQueryableSerializer`1"] = 3,
                ["IQueryableSerializer"] = 2,
                ["ISetWindowFieldsPartitionSerializer"] = 1, // InputSerializer
                ["ISetWindowFieldsPartitionSerializer`1"] = 16, // 3 properties, the field, the explicit accessor, Deserialize 2, Equals, the 2 Serialize overloads 2 each, the explicit Deserialize 2, TryGetItemSerializationInfo, the constructor
                ["IWrappedEnumerableSerializer"] = 2, // 2 properties
                ["IgnoreNodeSerializer"] = 2, // Create (result, valueType)
                ["IgnoreSubtreeSerializer"] = 2,
                ["KeyValuePairWrappedValueSerializer"] = 3,
                ["KeyValuePairWrappedValueSerializer`2"] = 7, // 2 properties, 2 fields, Deserialize(context), the constructor 2
                ["ListSerializer"] = 2,
                ["ListSerializer`1"] = 4,
                ["NestedAsOrderedQueryableSerializer`1"] = 1, // the constructor
                ["NestedAsOrderedQueryableSerializer"] = 5, // Create 2, CreateIOrderedEnumerableOrNestedAsOrderedQueryableSerializer 3
                ["NestedAsQueryableSerializer`1"] = 1,
                ["NestedAsQueryableSerializer"] = 5,
                ["NumericConversionSerializer"] = 4, // Create (result, sourceType, targetType, sourceSerializer)
                ["NumericConversionSerializer`2"] = 4, // the field, Deserialize(context), Serialize(context), the constructor
                ["IPolymorphicArraySerializer"] = 1, // GetItemSerializer()
                ["PolymorphicArraySerializer"] = 3,
                ["PolymorphicArraySerializer`1"] = 7, // the field, Deserialize 2, the explicit GetItemSerializer, Serialize 2, the constructor
                ["StandardSerializers"] = 7, // BooleanSerializer, 2 fields, GetSerializer 2, TryGetSerializer 2
                ["TupleOrValueTupleSerializer"] = 3,
                ["UnknowableSerializer"] = 2,
                ["UpcastingSerializer"] = 4, // Create (result, baseType, derivedType, baseTypeSerializer)
                ["UpcastingSerializer`2"] = 11, // 3 properties, the field, Deserialize(context), Equals, Serialize(context), TryGetItemSerializationInfo, TryGetMemberSerializationInfo 2, the constructor
                ["IWrappedValueSerializer"] = 2,
                ["WrappedValueSerializer`1"] = 14, // 3 properties, 2 fields, the explicit accessor, Deserialize(context), Equals, Serialize(context), TryGetItemSerializationInfo, TryGetMemberSerializationInfo 2, the constructor 2
                ["WrappedValueSerializer"] = 3
            });
            visited.Should().HaveCount(245);
        }

        [Fact]
        public void Task4_pins()
        {
            // G19: the only flow attributes of the 63 types are [NotNullWhen(true)] on the 10 G4 outs (the copied Bson
            // TryGet*SerializationInfo shapes and StandardSerializers.TryGetSerializer)
            AllFlowAttributes(Task4Types()).Should().BeEquivalentTo(
                "DictionaryValueCollectionSerializer`2.TryGetItemSerializationInfo(serializationInfo): NotNullWhenAttribute(True)",
                "IEnumerableSerializerBase`2.TryGetItemSerializationInfo(serializationInfo): NotNullWhenAttribute(True)",
                "IGroupingSerializer`2.TryGetItemSerializationInfo(serializationInfo): NotNullWhenAttribute(True)",
                "IGroupingSerializer`2.TryGetMemberSerializationInfo(serializationInfo): NotNullWhenAttribute(True)",
                "ISetWindowFieldsPartitionSerializer`1.TryGetItemSerializationInfo(itemSerializationInfo): NotNullWhenAttribute(True)",
                "StandardSerializers.TryGetSerializer(serializer): NotNullWhenAttribute(True)",
                "UpcastingSerializer`2.TryGetItemSerializationInfo(serializationInfo): NotNullWhenAttribute(True)",
                "UpcastingSerializer`2.TryGetMemberSerializationInfo(serializationInfo): NotNullWhenAttribute(True)",
                "WrappedValueSerializer`1.TryGetItemSerializationInfo(serializationInfo): NotNullWhenAttribute(True)",
                "WrappedValueSerializer`1.TryGetMemberSerializationInfo(serializationInfo): NotNullWhenAttribute(True)");

            // G5: the 9 fixed-type serializers whose Deserialize maps BSON null to null declare the nullable value type in their
            // base type argument (flags: the base type, then its type arguments depth first; 2 = annotated)
            BaseTypeNullableFlags(typeof(L3S.IEnumerableSerializer<>)).Should().Equal(0, 2, 1, 1); // IEnumerableSerializerBase<IEnumerable<TItem>?, TItem>
            BaseTypeNullableFlags(typeof(L3S.IQueryableSerializer<>)).Should().Equal(0, 2, 1, 1);
            BaseTypeNullableFlags(typeof(L3S.IOrderedQueryableSerializer<>)).Should().Equal(0, 2, 1, 1);
            BaseTypeNullableFlags(typeof(L3S.IOrderedEnumerableSerializer<>)).Should().Equal(0, 2, 1, 1);
            BaseTypeNullableFlags(typeof(L3S.ListSerializer<>)).Should().Equal(0, 2, 1, 1); // EnumerableInterfaceImplementerSerializerBase<List<T>?, T>
            BaseTypeNullableFlags(typeof(L3S.HashSetSerializer<>)).Should().Equal(0, 2, 1, 1);
            BaseTypeNullableFlags(typeof(L3S.ICollectionSerializer<>)).Should().Equal(0, 2, 1); // EnumerableSerializerBase<ICollection<TItem>?>
            BaseTypeNullableFlags(typeof(L3S.DictionarySerializer<,>)).Should().Equal(0, 2, 1, 1, 1, 1); // DictionarySerializerBase<Dictionary<TKey, TValue>?, TKey, TValue>
            BaseTypeNullableFlags(typeof(L3S.DictionaryKeyCollectionSerializer<,>)).Should().Equal(0, 2, 1, 1); // EnumerableSerializerBase<Dictionary<TKey, TValue>.KeyCollection?>

            // G5: caller-chosen generics stay bare, and the fixed types that do not map BSON null stay non-null
            BaseTypeNullableFlags(typeof(L3S.IEnumerableSerializerBase<,>)).Should().Equal(0, 1); // SerializerBase<TEnumerable>
            BaseTypeNullableFlags(typeof(L3S.WrappedValueSerializer<>)).Should().Equal(0, 1);
            BaseTypeNullableFlags(typeof(L3S.KeyValuePairWrappedValueSerializer<,>)).Should().Equal(0, 1);
            BaseTypeNullableFlags(typeof(L3S.UnknowableSerializer<>)).Should().Equal(0, 1);
            BaseTypeNullableFlags(typeof(L3S.IgnoreNodeSerializer<>)).Should().Equal(0, 1);
            BaseTypeNullableFlags(typeof(L3S.IgnoreSubtreeSerializer<>)).Should().Equal(0, 1);
            BaseTypeNullableFlags(typeof(L3S.UpcastingSerializer<,>)).Should().Equal(0, 1);
            BaseTypeNullableFlags(typeof(L3S.IGroupingSerializer<,>)).Should().Equal(0, 1, 1, 1); // SerializerBase<IGrouping<TKey, TElement>>
            BaseTypeNullableFlags(typeof(L3S.PolymorphicArraySerializer<>)).Should().Equal(0, 1, 1); // SerializerBase<TItem[]>
            BaseTypeNullableFlags(typeof(L3S.DictionaryValueCollectionSerializer<,>)).Should().Equal(0, 1, 1, 1); // SerializerBase<Dictionary<TKey, TValue>.ValueCollection>
            InterfaceImplNullableFlag(typeof(L3S.ISetWindowFieldsPartitionSerializer<>), typeof(MongoDB.Bson.Serialization.IBsonSerializer<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(L3S.ISetWindowFieldsPartitionSerializer<>), typeof(MongoDB.Bson.Serialization.IBsonSerializer<>), 2).Should().Be(1);

            // G5: IEnumerableSerializerBase's constraint is loosened to IEnumerable<TItem>? so that its subclasses can pass <X?>
            TypeConstraintNullableFlag(typeof(L3S.IEnumerableSerializerBase<,>), "TEnumerable").Should().Be(2);

            // G6: where TKey : notnull on the three dictionary serializers (the BCL Dictionary<TKey, TValue> carries it)
            foreach (var type in new[] { typeof(L3S.DictionarySerializer<,>), typeof(L3S.DictionaryKeyCollectionSerializer<,>), typeof(L3S.DictionaryValueCollectionSerializer<,>) })
            {
                GenericParameterNotNull(type, "TKey").Should().BeTrue(type.Name);
                GenericParameterNotNull(type, "TValue").Should().BeFalse(type.Name);
            }

            // G2a: every Create factory returns the untyped IBsonSerializer (or IWrappedValueSerializer) non-null
            foreach (var type in Task4Types().Where(t => t.IsAbstract && t.IsSealed && t != typeof(L3S.StandardSerializers)))
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{method.Name}");
                }
            }

            // the typed IGroupingSerializer.Create<TKey, TElement> keeps a non-null IGrouping<TKey, TElement> (the annotated
            // GroupingWithOutputExpressionStageDefinitions and GroupByMethodToPipelineTranslator hold it in a typed slot)
            var typedCreate = Methods(typeof(L3S.IGroupingSerializer), "Create").Single(m => m.IsGenericMethodDefinition);
            NullableFlag(typedCreate.ReturnParameter, 1).Should().Be(1);
        }

        [Fact]
        public void Task4_interface_parity()
        {
            // the Bson IBsonArraySerializer/IBsonDocumentSerializer/IBsonSerializer shapes, on every serializer that declares one
            AssertInterfaceParity(typeof(L3S.IEnumerableSerializer<int>), typeof(MongoDB.Bson.Serialization.IBsonArraySerializer));
            AssertInterfaceParity(typeof(L3S.IGroupingSerializer<int, int>), typeof(MongoDB.Bson.Serialization.IBsonArraySerializer));
            AssertInterfaceParity(typeof(L3S.IGroupingSerializer<int, int>), typeof(MongoDB.Bson.Serialization.IBsonDocumentSerializer));
            AssertInterfaceParity(typeof(L3S.ISetWindowFieldsPartitionSerializer<int>), typeof(MongoDB.Bson.Serialization.IBsonArraySerializer));
            AssertInterfaceParity(typeof(L3S.ISetWindowFieldsPartitionSerializer<int>), typeof(IBsonSerializer));
            AssertInterfaceParity(typeof(L3S.DictionaryValueCollectionSerializer<string, int>), typeof(MongoDB.Bson.Serialization.IBsonArraySerializer));
            AssertInterfaceParity(typeof(L3S.UpcastingSerializer<object, string>), typeof(MongoDB.Bson.Serialization.IBsonArraySerializer));
            AssertInterfaceParity(typeof(L3S.UpcastingSerializer<object, string>), typeof(MongoDB.Bson.Serialization.IBsonDocumentSerializer));
            AssertInterfaceParity(typeof(L3S.WrappedValueSerializer<int>), typeof(MongoDB.Bson.Serialization.IBsonArraySerializer));
            AssertInterfaceParity(typeof(L3S.WrappedValueSerializer<int>), typeof(MongoDB.Bson.Serialization.IBsonDocumentSerializer));

            // the 2g marker interfaces that declare members
            AssertInterfaceParity(typeof(L3S.WrappedValueSerializer<int>), typeof(L3S.IWrappedValueSerializer));
            AssertInterfaceParity(typeof(L3S.KeyValuePairWrappedValueSerializer<string, int>), typeof(L3S.IWrappedValueSerializer));
            AssertInterfaceParity(typeof(L3S.IGroupingSerializer<int, int>), typeof(L3S.IWrappedEnumerableSerializer));
            AssertInterfaceParity(typeof(L3S.ISetWindowFieldsPartitionSerializer<int>), typeof(L3S.ISetWindowFieldsPartitionSerializer));
            AssertInterfaceParity(typeof(L3S.ConvertEnumToIntegralTypeSerializer<BsonType, int, long>), typeof(L3S.IConvertEnumToIntegralTypeSerializer));
            AssertInterfaceParity(typeof(L3S.ConvertIntegralTypeToEnumSerializer<long, int, BsonType>), typeof(L3S.IConvertIntegralTypeToEnumSerializer));
            AssertInterfaceParity(typeof(L3S.PolymorphicArraySerializer<object>), typeof(L3S.IPolymorphicArraySerializer));

            // the BCL IOrderedEnumerable<TItem> (non-null type argument; the comparer position is pinned by the sweep, the
            // net6.0+ BCL shape)
            var wrapper = Nested(typeof(L3S.IOrderedEnumerableSerializer<>), "IOrderedEnumerableWrapper");
            InterfaceImplNullableFlag(wrapper, typeof(IOrderedEnumerable<>), 1).Should().Be(1);
            Param(wrapper.GetMethod("CreateOrderedEnumerable"), "comparer").GenericTypeArguments.Should().ContainSingle();
        }

        private static object DeserializeValue(IBsonSerializer serializer, BsonValue value)
        {
            using var reader = new MongoDB.Bson.IO.BsonDocumentReader(new BsonDocument("v", value));
            reader.ReadStartDocument();
            MongoDB.Bson.IO.IBsonReaderExtensions.ReadName(reader, "v");
            return MongoDB.Bson.Serialization.IBsonSerializerExtensions.Deserialize(serializer, MongoDB.Bson.Serialization.BsonDeserializationContext.CreateRoot(reader));
        }

        private static object DeserializeDocument(IBsonSerializer serializer, BsonDocument document)
        {
            using var reader = new MongoDB.Bson.IO.BsonDocumentReader(document);
            return MongoDB.Bson.Serialization.IBsonSerializerExtensions.Deserialize(serializer, MongoDB.Bson.Serialization.BsonDeserializationContext.CreateRoot(reader));
        }

        private static BsonValue SerializeValue(IBsonSerializer serializer, object value)
        {
            var document = new BsonDocument();
            using (var writer = new MongoDB.Bson.IO.BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                MongoDB.Bson.Serialization.IBsonSerializerExtensions.Serialize(serializer, MongoDB.Bson.Serialization.BsonSerializationContext.CreateRoot(writer), value);
                writer.WriteEndDocument();
            }

            return document["v"];
        }

        [Fact]
        public void Serializer_factories_build_the_same_closed_types()
        {
            // G2a: each Create factory closes its generic class with MakeGenericType and Activator.CreateInstance (non-null
            // for a class); the closed types are unchanged
            var int32 = Int32Serializer.Instance;
            var str = StringSerializer.Instance;
            L3S.ConvertEnumToIntegralTypeSerializer.Create(typeof(BsonType), Int64Serializer.Instance).Should().BeOfType<L3S.ConvertEnumToIntegralTypeSerializer<BsonType, int, long>>();
            L3S.ConvertIntegralTypeToEnumSerializer.Create(typeof(long), new EnumSerializer<BsonType>()).Should().BeOfType<L3S.ConvertIntegralTypeToEnumSerializer<long, int, BsonType>>();
            L3S.DictionaryKeyCollectionSerializer.Create(str, int32).Should().BeOfType<L3S.DictionaryKeyCollectionSerializer<string, int>>();
            L3S.DictionarySerializer.Create(MongoDB.Bson.Serialization.Options.DictionaryRepresentation.Document, str, int32).Should().BeOfType<L3S.DictionarySerializer<string, int>>();
            L3S.DictionaryValueCollectionSerializer.Create(str, int32).Should().BeOfType<L3S.DictionaryValueCollectionSerializer<string, int>>();
            L3S.HashSetSerializer.Create(int32).Should().BeOfType<L3S.HashSetSerializer<int>>();
            L3S.ICollectionSerializer.Create(int32).Should().BeOfType<L3S.ICollectionSerializer<int>>();
            L3S.IEnumerableSerializer.Create(int32).Should().BeOfType<L3S.IEnumerableSerializer<int>>();
            L3S.IEnumerableOrIQueryableSerializer.Create(typeof(IQueryable<int>), int32).Should().BeOfType<L3S.IQueryableSerializer<int>>();
            L3S.IgnoreNodeSerializer.Create(typeof(int)).Should().BeOfType<L3S.IgnoreNodeSerializer<int>>();
            L3S.IgnoreSubtreeSerializer.Create(typeof(int)).Should().BeOfType<L3S.IgnoreSubtreeSerializer<int>>();
            L3S.IGroupingSerializer.Create(int32, str).Should().BeOfType<L3S.IGroupingSerializer<int, string>>();
            L3S.IOrderedEnumerableSerializer.Create(int32).Should().BeOfType<L3S.IOrderedEnumerableSerializer<int>>();
            L3S.IOrderedEnumerableOrIOrderedQueryableSerializer.Create(typeof(IOrderedQueryable<int>), int32).Should().BeOfType<L3S.IOrderedQueryableSerializer<int>>();
            L3S.IOrderedQueryableSerializer.Create(int32).Should().BeOfType<L3S.IOrderedQueryableSerializer<int>>();
            L3S.IQueryableSerializer.Create(int32).Should().BeOfType<L3S.IQueryableSerializer<int>>();
            L3S.KeyValuePairWrappedValueSerializer.Create(str, int32).Should().BeOfType<L3S.KeyValuePairWrappedValueSerializer<string, int>>();
            L3S.ListSerializer.Create(int32).Should().BeOfType<L3S.ListSerializer<int>>();
            L3S.NestedAsOrderedQueryableSerializer.Create(int32).Should().BeOfType<L3S.NestedAsOrderedQueryableSerializer<int>>();
            L3S.NestedAsQueryableSerializer.Create(int32).Should().BeOfType<L3S.NestedAsQueryableSerializer<int>>();
            L3S.NumericConversionSerializer.Create(typeof(int), typeof(long), int32).Should().BeOfType<L3S.NumericConversionSerializer<int, long>>();
            L3S.PolymorphicArraySerializer.Create(typeof(object), new IBsonSerializer[] { int32, str }).Should().BeOfType<L3S.PolymorphicArraySerializer<object>>();
            L3S.UnknowableSerializer.Create(typeof(int)).Should().BeOfType<L3S.UnknowableSerializer<int>>();
            L3S.UpcastingSerializer.Create(typeof(object), typeof(string), ObjectSerializer.Instance).Should().BeOfType<L3S.UpcastingSerializer<object, string>>();
            L3S.WrappedValueSerializer.Create("_v", int32).Should().BeOfType<L3S.WrappedValueSerializer<int>>();
            L3S.TupleOrValueTupleSerializer.Create(typeof(Tuple<int>), new IBsonSerializer[] { int32 }).ValueType.Should().Be(typeof(Tuple<int>));
        }

        [Fact]
        public void Serializers_map_BSON_null_as_before()
        {
            // G5: the <X?> serializers deserialize BSON null to null (IEnumerableSerializerBase's pass-through default! and the
            // Bson bases) and read arrays as before
            var enumerableSerializer = L3S.IEnumerableSerializer.Create(Int32Serializer.Instance);
            DeserializeValue(enumerableSerializer, BsonNull.Value).Should().BeNull();
            ((IEnumerable<int>)DeserializeValue(enumerableSerializer, new BsonArray { 1, 2 })).Should().Equal(1, 2);
            SerializeValue(enumerableSerializer, null).Should().Be(BsonNull.Value);
            DeserializeValue(L3S.IQueryableSerializer.Create(Int32Serializer.Instance), BsonNull.Value).Should().BeNull();
            DeserializeValue(L3S.ListSerializer.Create(StringSerializer.Instance), BsonNull.Value).Should().BeNull();
            ((List<string>)DeserializeValue(L3S.ListSerializer.Create(StringSerializer.Instance), new BsonArray { "a", BsonNull.Value })).Should().Equal("a", null);
            DeserializeValue(L3S.HashSetSerializer.Create(Int32Serializer.Instance), BsonNull.Value).Should().BeNull();
            DeserializeValue(L3S.DictionarySerializer.Create(MongoDB.Bson.Serialization.Options.DictionaryRepresentation.Document, StringSerializer.Instance, Int32Serializer.Instance), BsonNull.Value).Should().BeNull();

            // G5 pass-through: ICollectionSerializer.AddItem adds a null item as null
            var collectionSerializer = L3S.ICollectionSerializer.Create(StringSerializer.Instance);
            DeserializeValue(collectionSerializer, BsonNull.Value).Should().BeNull();
            ((ICollection<string>)DeserializeValue(collectionSerializer, new BsonArray { "a", BsonNull.Value })).Should().Equal("a", null);

            // G6: DictionaryKeyCollectionSerializer round-trips the keys; its hybrid exception: a null key throws
            // ArgumentNullException from Dictionary.Add, as before
            var keysSerializer = L3S.DictionaryKeyCollectionSerializer.Create(StringSerializer.Instance, Int32Serializer.Instance);
            var keys = (Dictionary<string, int>.KeyCollection)DeserializeValue(keysSerializer, new BsonArray { "a", "b" });
            keys.Should().Equal("a", "b");
            SerializeValue(keysSerializer, keys).Should().Be(new BsonArray { "a", "b" });
            DeserializeValue(keysSerializer, BsonNull.Value).Should().BeNull();
            Record.Exception(() => DeserializeValue(keysSerializer, new BsonArray { "a", BsonNull.Value })).Should().BeOfType<ArgumentNullException>();

            // R2: DictionaryValueCollectionSerializer reads the values of a dictionary in array-of-documents form; its hybrid
            // exception: a BSON null dictionary throws NullReferenceException, as before
            var valuesSerializer = L3S.DictionaryValueCollectionSerializer.Create(StringSerializer.Instance, Int32Serializer.Instance);
            ((Dictionary<string, int>.ValueCollection)DeserializeValue(valuesSerializer, new BsonArray { new BsonDocument { { "k", "a" }, { "v", 1 } } })).Should().Equal(1);
            Record.Exception(() => DeserializeValue(valuesSerializer, BsonNull.Value)).Should().BeOfType<NullReferenceException>();
            ((MongoDB.Bson.Serialization.IBsonArraySerializer)valuesSerializer).TryGetItemSerializationInfo(out var valuesItemInfo).Should().BeTrue();
            valuesItemInfo.NominalType.Should().Be(typeof(int));

            // G5 pass-through: PolymorphicArraySerializer stores a null item as null
            var polymorphicSerializer = L3S.PolymorphicArraySerializer.Create(typeof(object), new IBsonSerializer[] { Int32Serializer.Instance, StringSerializer.Instance });
            ((object[])DeserializeValue(polymorphicSerializer, new BsonArray { 1, BsonNull.Value })).Should().Equal(1, null);

            // G5 pass-through: UpcastingSerializer returns the base serializer's null; it forwards TryGet*SerializationInfo
            var upcastingSerializer = L3S.UpcastingSerializer.Create(typeof(object), typeof(string), ObjectSerializer.Instance);
            DeserializeValue(upcastingSerializer, BsonNull.Value).Should().BeNull();
            DeserializeValue(upcastingSerializer, "a").Should().Be("a");
            Record.Exception(() => ((MongoDB.Bson.Serialization.IBsonDocumentSerializer)upcastingSerializer).TryGetMemberSerializationInfo("x", out _)).Should().BeOfType<NotSupportedException>();
            var upcastingDocuments = (MongoDB.Bson.Serialization.IBsonDocumentSerializer)L3S.UpcastingSerializer.Create(typeof(BsonDocument), typeof(BsonDocument), BsonDocumentSerializer.Instance);
            upcastingDocuments.TryGetMemberSerializationInfo("x", out var upcastedMemberInfo).Should().BeTrue();
            upcastedMemberInfo.ElementName.Should().Be("x");
            var upcastingArrays = (MongoDB.Bson.Serialization.IBsonArraySerializer)L3S.UpcastingSerializer.Create(typeof(MongoDB.Bson.BsonArray), typeof(MongoDB.Bson.BsonArray), BsonArraySerializer.Instance);
            upcastingArrays.TryGetItemSerializationInfo(out var upcastedItemInfo).Should().BeTrue();
            upcastedItemInfo.Serializer.Should().NotBeNull();
        }

        [Fact]
        public void WrappedValueSerializer_reads_an_empty_document_as_default_and_builds_path_infos()
        {
            // G5 pass-through: { } deserializes to default (null for a reference type), which MaxAsync/MinAsync return as null
            var wrappedString = new L3S.WrappedValueSerializer<string>("_v", new StringSerializer());
            DeserializeDocument(wrappedString, new BsonDocument()).Should().BeNull();
            DeserializeDocument(wrappedString, new BsonDocument("_v", "a")).Should().Be("a");
            DeserializeDocument(new L3S.WrappedValueSerializer<int>("_v", Int32Serializer.Instance), new BsonDocument()).Should().Be(0);
            wrappedString.Equals(null).Should().BeFalse();

            // G4/G10: TryGetMemberSerializationInfo builds a path info from the inner member info's ElementName; false when the
            // inner serializer has no such member; TryGetItemSerializationInfo throws, as before
            var wrappedGrouping = new L3S.WrappedValueSerializer<IGrouping<int, int>>("_v", new L3S.IGroupingSerializer<int, int>(Int32Serializer.Instance, Int32Serializer.Instance));
            wrappedGrouping.TryGetMemberSerializationInfo("Key", out var keyInfo).Should().BeTrue();
            keyInfo.ElementPath.Should().Equal("_v", "_id");
            wrappedGrouping.TryGetMemberSerializationInfo("Nope", out _).Should().BeFalse();
            Record.Exception(() => wrappedGrouping.TryGetItemSerializationInfo(out _)).Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => wrappedString.TryGetMemberSerializationInfo("x", out _)).Should().BeOfType<InvalidOperationException>();

            // G10 hybrid: a nested WrappedValueSerializer returns a path info, whose ElementName getter throws, as before
            var nested = new L3S.WrappedValueSerializer<IGrouping<int, int>>("_w", wrappedGrouping);
            Record.Exception(() => nested.TryGetMemberSerializationInfo("Key", out _)).Should().BeOfType<InvalidOperationException>();

            // the KeyValuePair-wrapped value reads the v of a { k, v } document
            DeserializeDocument(L3S.KeyValuePairWrappedValueSerializer.Create(StringSerializer.Instance, Int32Serializer.Instance), new BsonDocument { { "k", "a" }, { "v", 1 } }).Should().Be(1);
        }

        [Fact]
        public void Grouping_partition_and_standard_serializers_behave_as_before()
        {
            // G4: StandardSerializers.TryGetSerializer hands out null on the false path
            L3S.StandardSerializers.TryGetSerializer(typeof(object), out var standard).Should().BeFalse();
            standard.Should().BeNull();
            L3S.StandardSerializers.TryGetSerializer(typeof(int), out standard).Should().BeTrue();
            standard.ValueType.Should().Be(typeof(int));
            Record.Exception(() => L3S.StandardSerializers.GetSerializer(typeof(object))).Should().BeOfType<ArgumentException>();

            // IGroupingSerializer: Equals(null) is false; the Key member info and the false path's null; the item info
            var groupingSerializer = new L3S.IGroupingSerializer<int, int>(Int32Serializer.Instance, Int32Serializer.Instance);
            groupingSerializer.Equals(null).Should().BeFalse();
            groupingSerializer.Equals(new L3S.IGroupingSerializer<int, int>(Int32Serializer.Instance, Int32Serializer.Instance)).Should().BeTrue();
            groupingSerializer.TryGetMemberSerializationInfo("Key", out var keyInfo).Should().BeTrue();
            keyInfo.ElementName.Should().Be("_id");
            groupingSerializer.TryGetMemberSerializationInfo("Other", out var otherInfo).Should().BeFalse();
            otherInfo.Should().BeNull();
            groupingSerializer.TryGetItemSerializationInfo(out var elementInfo).Should().BeTrue();
            elementInfo.ElementName.Should().BeNull();
            var grouping = (IGrouping<int, int>)DeserializeDocument(groupingSerializer, new BsonDocument { { "_id", 1 }, { "_elements", new BsonArray { 2, 3 } } });
            grouping.Key.Should().Be(1);
            grouping.Should().Equal(2, 3);
            Record.Exception(() => DeserializeValue(groupingSerializer, BsonNull.Value)).Should().BeOfType<InvalidOperationException>(); // no BSON null mapping

            // ISetWindowFieldsPartitionSerializer: not intended to be used, except for its item info
            var partitionSerializer = new L3S.ISetWindowFieldsPartitionSerializer<int>(Int32Serializer.Instance);
            Record.Exception(() => SerializeValue(partitionSerializer, null)).Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => ((IBsonSerializer)partitionSerializer).Deserialize(default, default)).Should().BeOfType<InvalidOperationException>();
            partitionSerializer.TryGetItemSerializationInfo(out var inputInfo).Should().BeTrue();
            inputInfo.Serializer.Should().BeSameAs(Int32Serializer.Instance);
            partitionSerializer.Equals(null).Should().BeFalse();

            // IOrderedEnumerableWrapper: ThenBy calls CreateOrderedEnumerable with a null comparer, which throws as before
            var ordered = (IOrderedEnumerable<int>)DeserializeValue(L3S.IOrderedEnumerableSerializer.Create(Int32Serializer.Instance), new BsonArray { 2, 1 });
            ordered.Should().Equal(2, 1);
            Record.Exception(() => ordered.ThenBy(x => x)).Should().BeOfType<InvalidOperationException>();
            DeserializeValue(L3S.IOrderedEnumerableSerializer.Create(Int32Serializer.Instance), BsonNull.Value).Should().BeNull();
        }

        // ---- Task 5: the SerializerFinders and the root files (MongoQuery, MongoQueryProvider, the grouping stages) ----

        // every type declared in the 21 Task 5 files (generic types as their definitions; the SerializerFinderVisitor partials
        // are one type; its private MethodCallSerializerDeducers and their MethodKey record struct included)
        private static Type[] Task5Types()
        {
            var deducers = Nested(typeof(L3F.SerializerFinderVisitor), "MethodCallSerializerDeducers");
            return new[]
            {
                typeof(MongoQuery<>), typeof(MongoQuery<,>), typeof(MongoQueryProvider), typeof(MongoQueryProvider<>),
                typeof(GroupingWithOutputExpressionStageDefinition<,,>), typeof(BucketWithOutputExpressionStageDefinition<,,>),
                typeof(BucketAutoWithOutputExpressionStageDefinition<,,>), typeof(GroupWithOutputExpressionStageDefinition<,,>),
                typeof(L3F.SerializerFinder), typeof(L3F.SerializerFinderVisitor), deducers, Nested(deducers, "MethodKey"),
                typeof(L3F.IReadOnlySerializerMap), typeof(L3F.SerializerMap)
            };
        }

        // the nullable reference positions: G12 (the 1n IMongoQueryProviderInternal/IMongoQueryProvider shapes copied by
        // MongoQueryProvider; the session and options every constructor takes (LinqProviderAdapter passes a possibly-null
        // implicit session, the Lookup-pipeline provider passes null for both); the collection or database that only one public
        // constructor sets; the executed query, null until a query executes; MongoQuery.LoggedStages); G13 (the bucket options
        // the public builders default to null, and the translation options RenderArgs carries); G16 (FindSerializers and the
        // visitor's never-read translation options, the IsKnown family that tolerates a null node, the null-returning helpers,
        // DeduceSerializer's null-tested serializer, the bindings and constructor the callers pass as null, the creator map
        // that is null without a constructor); the deducer lookups that return null for an unsupported method
        private static string[] Task5Nullable() => new[]
        {
            "MongoQuery`2.LoggedStages",
            "MongoQueryProvider._options", "MongoQueryProvider._session", "MongoQueryProvider..ctor(session)", "MongoQueryProvider..ctor(options)",
            "MongoQueryProvider.Client", "MongoQueryProvider.CollectionNamespace", "MongoQueryProvider.LoggedStages", "MongoQueryProvider.Options",
            "MongoQueryProvider.Session", "MongoQueryProvider.GetTranslationOptions()",
            "MongoQueryProvider`1._collection", "MongoQueryProvider`1._database", "MongoQueryProvider`1._executedQuery",
            "MongoQueryProvider`1..ctor(session)", "MongoQueryProvider`1..ctor(options)", // the 3 constructors
            "MongoQueryProvider`1.Client", "MongoQueryProvider`1.Collection", "MongoQueryProvider`1.CollectionNamespace", "MongoQueryProvider`1.Database",
            "MongoQueryProvider`1.LoggedStages", "MongoQueryProvider`1.GetTranslationOptions()",
            "GroupingWithOutputExpressionStageDefinition`3.RenderGroupingStage(translationOptions)", "GroupingWithOutputExpressionStageDefinition`3.RenderProjectStage(translationOptions)",
            "GroupingWithOutputExpressionStageDefinition`3.OptimizeGroupingStages(translationOptions)",
            "BucketWithOutputExpressionStageDefinition`3._options", "BucketWithOutputExpressionStageDefinition`3..ctor(options)", "BucketWithOutputExpressionStageDefinition`3.RenderGroupingStage(translationOptions)",
            "BucketAutoWithOutputExpressionStageDefinition`3._options", "BucketAutoWithOutputExpressionStageDefinition`3..ctor(options)", "BucketAutoWithOutputExpressionStageDefinition`3.RenderGroupingStage(translationOptions)",
            "GroupWithOutputExpressionStageDefinition`3.RenderGroupingStage(translationOptions)",
            "SerializerFinder.FindSerializers(translationOptions)",
            "SerializerFinderVisitor._translationOptions", "SerializerFinderVisitor..ctor(translationOptions)", "SerializerFinderVisitor.Visit(node)", "SerializerFinderVisitor.Visit()",
            "SerializerFinderVisitor.AreAllKnown(nodeSerializers)", "SerializerFinderVisitor.IsAnyKnown(nodeSerializer)",
            "SerializerFinderVisitor.IsItemSerializerKnown(node)", "SerializerFinderVisitor.IsItemSerializerKnown(itemSerializer)",
            "SerializerFinderVisitor.IsKnown(node)", "SerializerFinderVisitor.IsKnown(nodeSerializer)",
            "SerializerFinderVisitor.CreateCollectionSerializerFromCollectionSerializer()", "SerializerFinderVisitor.CreateCollectionSerializerFromItemSerializer()",
            "SerializerFinderVisitor.DeduceSerializer(serializer)",
            "SerializerFinderVisitor.CreateNewExpressionSerializer()", "SerializerFinderVisitor.CreateNewExpressionSerializer(bindings)",
            "SerializerFinderVisitor.CreateClassMap(constructorInfo)", "SerializerFinderVisitor.CreateClassMap(creatorMap)",
            "MethodCallSerializerDeducers.GetSerializerDeducer()", "MethodCallSerializerDeducers.CreateDynamicSerializerDeducer()",
            "SerializerMap.IsKnown(node)", "SerializerMap.IsKnown(serializer)"
        };

        [Fact]
        public void Task5_reflection_sweep()
        {
            var nullable = Task5Nullable();
            nullable.Should().HaveCount(54).And.OnlyHaveUniqueItems(); // G12 22, G13 10, G16 20, the deducer lookups 2

            var failures = new List<string>();
            var visited = SweepAll(Task5Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));

            // every reference position per type (independent of the annotations): fields, properties, the parameters and results
            // of the methods and constructors (bare type parameters and value types are skipped; an explicit interface property is
            // visited as a property and through its accessor; the record struct MethodKey's synthesized members are compiler-generated)
            var perType = visited.GroupBy(key => key.Substring(0, key.IndexOf('.'))).ToDictionary(g => g.Key, g => g.Count());
            perType.Should().Equal(new Dictionary<string, int>
            {
                ["MongoQuery`1"] = 2, // Execute(), ExecuteAsync()
                ["MongoQuery`2"] = 23, // 5 properties, 2 fields, the explicit Provider accessor, 7 method results, the 5 forwarder results, the constructors 3
                ["MongoQueryProvider"] = 21, // 7 properties, 2 fields, CreateQuery 2x2, Execute 3, ExecuteAsync 2, GetTranslationOptions, the constructor 2
                ["MongoQueryProvider`1"] = 35, // 7 properties, 5 fields, CreateQuery 2x2, Execute 4, ExecuteAsync 4, GetTranslationOptions, the constructors 3+3+4
                ["GroupingWithOutputExpressionStageDefinition`3"] = 19, // the field, Render result, RenderGroupingStage 5, RenderProjectStage 5, OptimizeGroupingStages 6, the constructor
                ["BucketWithOutputExpressionStageDefinition`3"] = 13, // OperatorName, 3 fields, RenderGroupingStage 5, the constructor 4
                ["BucketAutoWithOutputExpressionStageDefinition`3"] = 11, // OperatorName, 2 fields, RenderGroupingStage 5, the constructor 3
                ["GroupWithOutputExpressionStageDefinition`3"] = 9, // OperatorName, the field, RenderGroupingStage 5, the constructor 2
                ["SerializerFinder"] = 4, // FindSerializers (4 parameters)
                ["SerializerFinderVisitor"] = 91, // SerializationDomain, 3 fields, the 23 helper methods 40, the class-map helpers 20, the 14 Visit overrides 28, the constructor 3
                ["MethodCallSerializerDeducers"] = 165, // 8 fields, the 76 static Deduce* methods 153 (76 visitors, 75 expressions, DeduceWindowMethodSelectorParameterSerializer's partition and selector), GetSerializerDeducer 2, CreateDynamicSerializerDeducer 2
                ["MethodKey"] = 2, // Module, the constructor
                ["IReadOnlySerializerMap"] = 3, // GetSerializer 2, HasResultSerializer
                ["SerializerMap"] = 9 // the field, AddSerializer 2, GetSerializer 2, HasResultSerializer, IsNotKnown, IsKnown 2
            });
            visited.Should().HaveCount(407);
        }

        // the compiler-generated method of the local function `name` of `containingMethod` (the C# compiler names it
        // "<containingMethod>g__name|n_m")
        private static MethodInfo LocalFunctionOf(Type type, string containingMethod, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            return type.GetMethods(flags).Single(m => m.Name.StartsWith($"<{containingMethod}>g__{name}|"));
        }

        [Fact]
        public void Task5_pins()
        {
            // G19: the flow attributes of the 14 types (local functions included, their compiler-generated suffix removed):
            // [NotNullWhen(true)] on the 7 G4 outs and [NotNullIfNotNull] on the G3 Visit override
            AllFlowAttributes(Task5Types()).Select(s => Regex.Replace(s, @"\|\d+_\d+", "")).Should().BeEquivalentTo(
                "SerializerMap.IsKnown(serializer): NotNullWhenAttribute(True)",
                "SerializerFinderVisitor.AreAllKnown(nodeSerializers): NotNullWhenAttribute(True)",
                "SerializerFinderVisitor.IsAnyKnown(nodeSerializer): NotNullWhenAttribute(True)",
                "SerializerFinderVisitor.IsItemSerializerKnown(itemSerializer): NotNullWhenAttribute(True)",
                "SerializerFinderVisitor.IsKnown(nodeSerializer): NotNullWhenAttribute(True)",
                "SerializerFinderVisitor.<VisitNewArray>g__AllItemSerializersAreEqual(itemSerializer): NotNullWhenAttribute(True)",
                "SerializerFinderVisitor.<VisitUnary>g__IsConvertToNullableType(valueType): NotNullWhenAttribute(True)",
                "SerializerFinderVisitor.Visit(return): NotNullIfNotNullAttribute(node)");

            // G16: the local functions the sweep skips: the null-returning helpers and their nullable inputs
            var visitor = typeof(L3F.SerializerFinderVisitor);
            Return(LocalFunctionOf(visitor, "VisitBinary", "GetResultSerializer")).ReadState.Should().Be(NullabilityState.Nullable);
            Return(LocalFunctionOf(visitor, "VisitMemberInit", "GetResultSerializer")).ReadState.Should().Be(NullabilityState.Nullable);
            Return(LocalFunction(visitor, "GetNullablePropertySerializer")).ReadState.Should().Be(NullabilityState.Nullable);
            var createSerializer = LocalFunction(visitor, "CreateSerializer");
            Return(createSerializer).ReadState.Should().Be(NullabilityState.Nullable);
            Param(createSerializer, "constructor").ReadState.Should().Be(NullabilityState.Nullable);
            Param(LocalFunction(visitor, "AllItemSerializersAreEqual"), "itemSerializer").ReadState.Should().Be(NullabilityState.Nullable);
            Param(LocalFunction(visitor, "IsConvertToNullableType"), "valueType").ReadState.Should().Be(NullabilityState.Nullable);
            // Ruling: GetTargetSerializer never returns null (its is-null test is defensive), so it stays non-null
            Return(LocalFunction(visitor, "GetTargetSerializer")).ReadState.Should().Be(NullabilityState.NotNull);
            Return(LocalFunction(visitor, "GetConvertSerializer")).ReadState.Should().Be(NullabilityState.NotNull);

            // G1: the deducer registration accepts the TFM-conditional MethodInfo? members (and returns on null)
            var deducers = Nested(visitor, "MethodCallSerializerDeducers");
            Param(LocalFunction(deducers, "RegisterSerializerDeducer"), "method").ReadState.Should().Be(NullabilityState.Nullable);
            var methods = Param(LocalFunction(deducers, "RegisterSerializerDeducers"), "methods");
            methods.ReadState.Should().Be(NullabilityState.NotNull);
            methods.GenericTypeArguments.Single().ReadState.Should().Be(NullabilityState.Nullable);

            // G12: the forwarders copy the 1e/1n IMongoQueryableForwarder<T> Task<T?> results (raw flag 2 on the Task type
            // argument; the non-OrDefault forwarders keep a bare T, flag 1)
            foreach (var (name, flag) in new[] { ("FirstOrDefaultAsync", 2), ("SingleOrDefaultAsync", 2), ("FirstAsync", 1), ("SingleAsync", 1) })
            {
                var forwarder = typeof(MongoQuery<,>).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly).Single(m => m.Name.EndsWith("IMongoQueryableForwarder<TOutput>." + name));
                NullableFlag(forwarder.ReturnParameter, 1).Should().Be((byte)flag, name);
                NullableFlag(typeof(IMongoQueryableForwarder<>).GetMethod(name).ReturnParameter, 1).Should().Be((byte)flag, name);
            }

            // G12: MongoQuery<TDocument, TOutput> and MongoQueryProvider<TDocument> declare their interfaces with non-null type arguments
            InterfaceImplNullableFlag(typeof(MongoQuery<,>), typeof(IOrderedQueryable<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(MongoQuery<,>), typeof(IAsyncCursorSource<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(MongoQuery<,>), typeof(IMongoQueryableForwarder<>), 1).Should().Be(1);

            // G13: the out serializers of the grouping stages stay non-null (the typed IGroupingSerializer.Create results)
            foreach (var type in new[] { typeof(BucketWithOutputExpressionStageDefinition<,,>), typeof(BucketAutoWithOutputExpressionStageDefinition<,,>), typeof(GroupWithOutputExpressionStageDefinition<,,>) })
            {
                var render = Methods(type, "RenderGroupingStage").Single();
                NullableFlag(render.GetParameters().Single(p => p.Name == "groupingOutputSerializer"), 0).Should().Be(1, type.Name);
            }

            // the field names that MongoQueryProviderTests reads by reflection are unchanged
            typeof(MongoQueryProvider).GetField("_options", BindingFlags.NonPublic | BindingFlags.Instance).Should().NotBeNull();
            typeof(MongoQueryProvider).GetField("_session", BindingFlags.NonPublic | BindingFlags.Instance).Should().NotBeNull();
            typeof(MongoQueryProvider<>).GetField("_collection", BindingFlags.NonPublic | BindingFlags.Instance).Should().NotBeNull();
        }

        [Fact]
        public void Task5_interface_parity()
        {
            // G12: MongoQueryProvider copies the 1n IMongoQueryProviderInternal and IMongoQueryProvider shapes
            AssertInterfaceParity(typeof(MongoQueryProvider<BsonDocument>), typeof(IMongoQueryProviderInternal));
            AssertInterfaceParity(typeof(MongoQueryProvider<BsonDocument>), typeof(IMongoQueryProvider));
            AssertInterfaceParity(typeof(MongoQuery<BsonDocument, BsonDocument>), typeof(IMongoQueryableForwarder<BsonDocument>));
            AssertInterfaceParity(typeof(MongoQuery<BsonDocument, BsonDocument>), typeof(IAsyncCursorSource<BsonDocument>));
            AssertInterfaceParity(typeof(L3F.SerializerMap), typeof(L3F.IReadOnlySerializerMap));

            // G20: the sync/async twins are annotated identically
            AssertAsyncTwinParity(typeof(MongoQuery<>)).Should().Be(1); // Execute/ExecuteAsync
            AssertAsyncTwinParity(typeof(MongoQuery<,>)).Should().Be(2); // Execute/ExecuteAsync, ToCursor/ToCursorAsync
            AssertAsyncTwinParity(typeof(MongoQueryProvider)).Should().Be(1); // Execute<TResult>/ExecuteAsync<TResult>
            AssertAsyncTwinParity(typeof(MongoQueryProvider<>)).Should().Be(2); // the Expression and the ExecutableQuery overloads
        }

        private sealed class T5Document
        {
            public int Id { get; set; }
            public int A { get; set; }
            public Tuple<int, int> T { get; set; }
            public int? N { get; set; }
            public Dictionary<string, int> D { get; set; }
            public void Frobnicate() { }
        }

        private sealed class T5Result
        {
            public int Min { get; set; }
            public int Count { get; set; }
        }

        // a Nullable<int> serializer that is not an INullableSerializer, and a dictionary serializer that is not an
        // IBsonDictionarySerializer (the third-party shapes the SerializerFinder hybrids name)
        private sealed class NotINullableSerializer : SerializerBase<int?>
        {
        }

        private sealed class NotIBsonDictionarySerializer : SerializerBase<Dictionary<string, int>>
        {
        }

        private static MongoDB.Bson.Serialization.IBsonSerializer<T5Document> T5DocumentSerializer()
        {
            // a class map built locally and never registered
            var classMap = new MongoDB.Bson.Serialization.BsonClassMap<T5Document>(cm => cm.AutoMap());
            classMap.Freeze();
            return new MongoDB.Bson.Serialization.BsonClassMapSerializer<T5Document>(classMap);
        }

        private static L3F.SerializerMap FindSerializers(LambdaExpression lambda, IBsonSerializer parameterSerializer)
        {
            var map = new L3F.SerializerMap();
            map.AddSerializer(lambda.Parameters.Single(), parameterSerializer);
            L3F.SerializerFinder.FindSerializers(MongoDB.Bson.Serialization.BsonSerializer.DefaultSerializationDomain, lambda.Body, translationOptions: null, map);
            return map;
        }

        [Fact]
        public void Lookup_provider_and_serializer_map_hand_out_null_as_before()
        {
            // G12: the Lookup-pipeline provider (LookupMethodToPipelineTranslator) has no collection, database, session or options
            var provider = new MongoQueryProvider<BsonDocument>(MongoDB.Bson.Serialization.BsonSerializer.DefaultSerializationDomain, BsonDocumentSerializer.Instance, session: null, options: null);
            provider.Client.Should().BeNull();
            provider.CollectionNamespace.Should().BeNull();
            provider.LoggedStages.Should().BeNull();
            provider.Session.Should().BeNull();
            provider.Options.Should().BeNull();
            provider.Collection.Should().BeNull();
            provider.Database.Should().BeNull();
            provider.GetTranslationOptions().Should().BeNull();
            provider.PipelineInputSerializer.Should().BeSameAs(BsonDocumentSerializer.Instance);
            var query = new MongoQuery<BsonDocument, BsonDocument>(provider);
            query.LoggedStages.Should().BeNull();
            Record.Exception(() => provider.Execute(Expression.Constant(1))).Should().BeOfType<NotImplementedException>();

            // G16: SerializerMap.IsKnown tolerates a null node and hands out null on the false path
            var map = new L3F.SerializerMap();
            map.IsKnown(null, out var serializer).Should().BeFalse();
            serializer.Should().BeNull();
            var node = Expression.Constant(1);
            map.IsNotKnown(node).Should().BeTrue();
            map.AddSerializer(node, Int32Serializer.Instance);
            map.IsKnown(node, out serializer).Should().BeTrue();
            serializer.Should().BeSameAs(Int32Serializer.Instance);
            map.HasResultSerializer(node).Should().BeTrue();
            Record.Exception(() => map.GetSerializer(Expression.Constant(2))).Should().BeOfType<ExpressionNotSupportedException>();
        }

        [Fact]
        public void SerializerFinder_deduces_serializers_as_before()
        {
            var documentSerializer = T5DocumentSerializer();

            // G16: FindSerializers takes null translation options (as all the SerializerFinder tests do)
            var add = TestHelpers.MakeLambda((T5Document x) => x.Id + 1);
            FindSerializers(add, documentSerializer).GetSerializer(add.Body).Should().BeOfType<Int32Serializer>();

            // G16: the deducer lookup returns null for an unsupported method (and the registered deducer otherwise; neither call
            // adds to the deducer cache)
            var getSerializerDeducer = Nested(typeof(L3F.SerializerFinderVisitor), "MethodCallSerializerDeducers").GetMethod("GetSerializerDeducer");
            getSerializerDeducer.Invoke(null, new object[] { typeof(T5Document).GetMethod(nameof(T5Document.Frobnicate)) }).Should().BeNull();
            getSerializerDeducer.Invoke(null, new object[] { EnumerableMethod.AllWithPredicate }).Should().NotBeNull();

            // G2: an IndexExpression over an indexer property (Expression.MakeIndex) deduces the dictionary value serializer
            var d = Expression.Parameter(typeof(Dictionary<string, int>), "d");
            var index = Expression.Lambda(Expression.MakeIndex(d, typeof(Dictionary<string, int>).GetProperty("Item"), new[] { Expression.Constant("a") }), d);
            var dictionarySerializer = MongoDB.Bson.Serialization.BsonSerializer.LookupSerializer<Dictionary<string, int>>();
            FindSerializers(index, dictionarySerializer).GetSerializer(index.Body).Should().BeOfType<Int32Serializer>();

            // the hybrids' exception halves, as before: a hand-built Expression.ArrayAccess has no Indexer
            var a = Expression.Parameter(typeof(int[]), "a");
            var arrayAccess = Expression.Lambda(Expression.ArrayAccess(a, Expression.Constant(0)), a);
            Record.Exception(() => FindSerializers(arrayAccess, new ArraySerializer<int>())).Should().BeOfType<NullReferenceException>();

            // a Nullable<int> member serializer that is not an INullableSerializer gives a null .Value serializer
            var value = TestHelpers.MakeLambda((int? n) => n.Value);
            Record.Exception(() => FindSerializers(value, new NotINullableSerializer())).Should().BeOfType<NullReferenceException>();
            FindSerializers(value, new NullableSerializer<int>()).GetSerializer(value.Body).Should().BeOfType<Int32Serializer>();

            // a dictionary serializer that is not an IBsonDictionarySerializer gives a null ContainsKey key serializer
            var containsKey = TestHelpers.MakeLambda((Dictionary<string, int> x) => x.ContainsKey("a"));
            Record.Exception(() => FindSerializers(containsKey, new NotIBsonDictionarySerializer())).Should().BeOfType<NullReferenceException>();
            FindSerializers(containsKey, dictionarySerializer).GetSerializer(containsKey.Body).Should().BeOfType<BooleanSerializer>();

            // pre-existing (record only): DeduceTupleOrValueTupleCreateMethodSerializers indexes Arguments[1..Count], so a
            // Tuple.Create call whose result serializer is known before its arguments' throws ArgumentOutOfRangeException
            var tupleCreate = TestHelpers.MakeLambda((T5Document x) => Tuple.Create(x.A, 2) == x.T);
            Record.Exception(() => FindSerializers(tupleCreate, documentSerializer)).Should().BeOfType<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void SerializerFinder_null_AppendStage_constant_throws_as_before()
        {
            // the stageConstantExpression.Value! hybrid's exception half, as before: an AppendStage call nested in a lambda
            // (for example a Lookup pipeline) whose captured stage is null reaches DeduceAppendStageMethodSerializers as a null
            // constant, which throws NullReferenceException at stageDefinition.Render (no result serializer is given)
            var q = Expression.Parameter(typeof(IQueryable<T5Document>), "q");
            var appendStage = MongoQueryableMethod.AppendStage.MakeGenericMethod(typeof(T5Document), typeof(BsonDocument));
            var call = Expression.Call(
                appendStage,
                q,
                Expression.Constant(null, typeof(PipelineStageDefinition<T5Document, BsonDocument>)),
                Expression.Constant(null, typeof(MongoDB.Bson.Serialization.IBsonSerializer<BsonDocument>)));
            var lambda = Expression.Lambda(call, q);

            var exception = Record.Exception(() => FindSerializers(lambda, new L3S.IQueryableSerializer<T5Document>(T5DocumentSerializer())));
            exception.Should().BeOfType<NullReferenceException>();
            exception.StackTrace.Should().Contain("DeduceAppendStageMethodSerializers");
        }

        [Fact]
        public void Grouping_stages_render_with_null_options_as_before()
        {
            // G13: the public builders pass their null default options and RenderArgs' null translation options through; the
            // $bucketAuto key serializer is cast (nullability only) to the non-null IGrouping key type
            var args = new RenderArgs<T5Document>(T5DocumentSerializer(), MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry);
            var bucketAuto = PipelineStageDefinitionBuilder.BucketAuto<T5Document, int, T5Result>(x => x.A, 2, g => new T5Result { Min = g.Key.Min, Count = g.Count() });
            var renderedBucketAuto = bucketAuto.Render(args);
            renderedBucketAuto.Documents.First().GetElement(0).Name.Should().Be("$bucketAuto");
            renderedBucketAuto.OutputSerializer.ValueType.Should().Be(typeof(T5Result));

            var bucket = PipelineStageDefinitionBuilder.Bucket<T5Document, int, T5Result>(x => x.A, new[] { 0, 10 }, g => new T5Result { Min = g.Key, Count = g.Count() });
            bucket.Render(args).Documents.First().GetElement(0).Name.Should().Be("$bucket");

            var group = PipelineStageDefinitionBuilder.Group<T5Document, int, T5Result>(x => x.A, g => new T5Result { Min = g.Key, Count = g.Count() });
            group.Render(args).Documents.First().GetElement(0).Name.Should().Be("$group");
        }
    }
}
#endif
