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
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Clusters.ServerSelectors;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Helpers;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Operations;
using MongoDB.Driver.Core.Operations.ElementNameValidators;
using MongoDB.Driver.Core.Servers;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests.Core
{
    // Contract tests for the nullable rollout of the Driver's internal Core/Operations types (Pass 2e): annotations that
    // encode a deliberate decision must be visible through reflection. Every type here is internal (reached through the
    // test project's InternalsVisibleTo, or through BindingFlags.NonPublic for private members). These tests never connect
    // to a server, never execute an operation against a binding that reaches a server, and register nothing globally.
    public class NullableInternalOperationsContractTests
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
        // reports Unknown or Nullable whether or not '?' was written (copied from NullableRootFacadesContractTests.cs).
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
        // and constructor parameters and results; compiler-generated members are skipped), keyed "Type.Property",
        // "Type.Method(parameter)", "Type.Method()" (return); the methods named "Type.Method" in arityKeyed (overloads whose
        // positions differ) are keyed "Type.Method/N(parameter)" and "Type.Method/N()", N being the parameter count
        private static List<string> SweepAll(IEnumerable<Type> types, string[] nullable, ICollection<string> failures, string[] arityKeyed = null)
        {
            var visited = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static bool IsGenerated(MemberInfo m) => m.Name.StartsWith("<") || m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false);
            static bool IsValueByRef(ParameterInfo p) => p.ParameterType.IsByRef && p.ParameterType.GetElementType().IsValueType;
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
                    var name = arityKeyed != null && arityKeyed.Contains($"{type.Name}.{method.Name}") ? $"{method.Name}/{method.GetParameters().Length}" : method.Name;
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

        // E18: every method Foo declared by the type that has a FooAsync twin (the same parameter types, apart from a trailing
        // CancellationToken of the twin; compared by name, so the twins of generic methods match although each declares its
        // own type parameters) is annotated identically: the parameters carry the same nullability, and the Task<T> element
        // of FooAsync carries Foo's return nullability (the raw flag for a bare type parameter, whose NullabilityInfo state
        // is TFM-variable). Returns the number of twin pairs compared.
        private static int AssertAsyncTwinParity(Type type)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var methods = type.GetMethods(flags);
            var pairs = 0;
            foreach (var asyncMethod in methods.Where(m => m.Name.EndsWith("Async")))
            {
                var asyncParameters = asyncMethod.GetParameters();
                if (asyncParameters.Length > 0 && asyncParameters[asyncParameters.Length - 1].ParameterType == typeof(CancellationToken))
                {
                    asyncParameters = asyncParameters.Take(asyncParameters.Length - 1).ToArray();
                }

                var syncName = asyncMethod.Name.Substring(0, asyncMethod.Name.Length - "Async".Length);
                var syncMethod = methods.SingleOrDefault(m => m.Name == syncName && m.GetParameters().Select(p => p.ParameterType.ToString()).SequenceEqual(asyncParameters.Select(p => p.ParameterType.ToString())));
                if (syncMethod == null)
                {
                    continue;
                }

                pairs++;
                var syncParameters = syncMethod.GetParameters();
                for (var i = 0; i < syncParameters.Length; i++)
                {
                    var because = $"{type.Name}.{asyncMethod.Name} parameter {asyncParameters[i].Name} vs {syncName}";
                    if (syncParameters[i].ParameterType.IsGenericParameter)
                    {
                        NullableFlag(asyncParameters[i], 0).Should().Be(NullableFlag(syncParameters[i], 0), because);
                    }
                    else if (!syncParameters[i].ParameterType.IsValueType)
                    {
                        var syncInfo = __context.Create(syncParameters[i]);
                        var asyncInfo = __context.Create(asyncParameters[i]);
                        asyncInfo.ReadState.Should().Be(syncInfo.ReadState, because);
                        GenericArgumentStates(asyncInfo).Should().Equal(GenericArgumentStates(syncInfo), because);
                    }
                }

                if (syncMethod.ReturnType == typeof(void) || !asyncMethod.ReturnType.IsGenericType)
                {
                    continue;
                }

                var resultBecause = $"{type.Name}.{asyncMethod.Name} Task element vs the {syncName} return";
                if (syncMethod.ReturnType.IsGenericParameter)
                {
                    NullableFlag(asyncMethod.ReturnParameter, 1).Should().Be(NullableFlag(syncMethod.ReturnParameter, 0), resultBecause);
                }
                else if (!syncMethod.ReturnType.IsValueType)
                {
                    var syncResult = Return(syncMethod);
                    var asyncElement = Return(asyncMethod).GenericTypeArguments[0];
                    asyncElement.ReadState.Should().Be(syncResult.ReadState, resultBecause);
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
        // NullableAttribute (copied from NullableRootGridFsSearchEncryptionContractTests.cs).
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

        // ---- Task 1: operation contracts, clocks, concern/query/retryability helpers and leaf enums ----

        // every type declared in the 15 Task 1 files (IOperation.cs declares the two operation interfaces, IRetryableOperation.cs
        // the four retryable ones, OperationClock.cs both clocks, RetryabilityHelper.cs its nested constants class; the
        // obsolete MapReduceOutputMode is reached by name, so the test needs no CS0618 suppression)
        private static Type[] Task1Types() => new[]
        {
            typeof(IReadOperation<>), typeof(IWriteOperation<>), typeof(IExecutableInRetryableReadContext<>),
            typeof(IExecutableInRetryableWriteContext<>), typeof(IRetryableReadOperation<>), typeof(IRetryableWriteOperation<>),
            typeof(ICommandCreator), typeof(IOperationClock), typeof(OperationClock), typeof(NoOperationClock),
            typeof(WriteConcernHelper), typeof(ReadConcernHelper), typeof(QueryHelper), typeof(RetryabilityHelper),
            Nested(typeof(RetryabilityHelper), "OperationRetryBackpressureConstants"), typeof(IndexNameHelper),
            typeof(ElementDeserializer<>), typeof(ElementNameValidatorFactory), typeof(UpdateType), typeof(WriteRequestType),
            typeof(UpdateType).Assembly.GetType("MongoDB.Driver.Core.Operations.MapReduceOutputMode", throwOnError: true)
        };

        private static string[] Task1ArityKeyed() => new[] { "QueryHelper.CreateReadPreferenceDocument" };

        // the nullable reference positions: E2, the operation names (the retryable insert/update/delete commands and the
        // command operations created without a name report null), the retryable write concern (null means the server
        // default) and the operation clocks (null until advanced; NoOperationClock never advances; GreaterOperationTime
        // tolerates and returns null); E6, the read concern helpers (CommandWireProtocol passes the handshake-time null
        // description; each returns null on a path); the write concern helper (a null concern gives no document); the query
        // helper (a null read preference, or one the server needs no document for, gives null); and Equals(object?)
        private static string[] Task1Nullable() => new[]
        {
            "IReadOperation`1.OperationName", "IWriteOperation`1.OperationName", "IRetryableWriteOperation`1.WriteConcern",
            "IOperationClock.OperationTime", "OperationClock.OperationTime", "OperationClock._operationTime",
            "OperationClock.GreaterOperationTime(x)", "OperationClock.GreaterOperationTime(y)", "OperationClock.GreaterOperationTime()",
            "NoOperationClock.OperationTime",
            "WriteConcernHelper.GetEffectiveWriteConcern(writeConcern)", "WriteConcernHelper.GetEffectiveWriteConcern()",
            "ReadConcernHelper.GetReadConcernForCommand(connectionDescription)", "ReadConcernHelper.GetReadConcernForCommand()",
            "ReadConcernHelper.GetReadConcernForWriteCommand(connectionDescription)", "ReadConcernHelper.GetReadConcernForWriteCommand()",
            "ReadConcernHelper.GetReadConcernForFirstCommandInTransaction(connectionDescription)", "ReadConcernHelper.GetReadConcernForFirstCommandInTransaction()",
            "ReadConcernHelper.GetReadConcernForSnapshotSession(connectionDescription)", "ReadConcernHelper.GetReadConcernForSnapshotSession()",
            "ReadConcernHelper.ToBsonDocument(connectionDescription)", "ReadConcernHelper.ToBsonDocument()",
            "ReadConcernHelper.AreSessionsSupported(connectionDescription)",
            "QueryHelper.CreateReadPreferenceDocument/3(readPreference)", "QueryHelper.CreateReadPreferenceDocument/3()",
            "QueryHelper.CreateReadPreferenceDocument/1(readPreference)", "QueryHelper.CreateReadPreferenceDocument/1()",
            "ElementDeserializer`1.Equals(obj)"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var nullable = Task1Nullable();
            nullable.Should().HaveCount(28).And.OnlyHaveUniqueItems(); // E2 10 + E6 11 + WriteConcernHelper 2 + QueryHelper 4 + Equals 1

            var failures = new List<string>();
            var visited = SweepAll(Task1Types(), nullable, failures, Task1ArityKeyed());

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(113); // every reference position of the 21 types (independent of the annotations), counted by hand:
            // IReadOperation 6, IWriteOperation 6, IExecutableInRetryableReadContext 5, IExecutableInRetryableWriteContext 5,
            // IRetryableReadOperation 5, IRetryableWriteOperation 6, ICommandCreator 3, IOperationClock 2, OperationClock 6,
            // NoOperationClock 2, WriteConcernHelper 3, ReadConcernHelper 18, QueryHelper 4, RetryabilityHelper 29 (5 const and
            // 7 static readonly fields, 17 parameters and results), OperationRetryBackpressureConstants 0, IndexNameHelper 4,
            // ElementDeserializer 8, ElementNameValidatorFactory 1, the three enums 0
        }

        [Fact]
        public void Task1_pins()
        {
            // E2: TResult stays bare on every operation interface (raw flag 1, not annotated), Task<TResult> too
            foreach (var type in new[] { typeof(IReadOperation<>), typeof(IWriteOperation<>) })
            {
                NullableFlag(Methods(type, "Execute").Single().ReturnParameter, 0).Should().Be(1, $"{type.Name}.Execute returns a bare TResult");
                NullableFlag(Methods(type, "ExecuteAsync").Single().ReturnParameter, 1).Should().Be(1, $"{type.Name}.ExecuteAsync returns Task<TResult>");
            }

            foreach (var type in new[] { typeof(IRetryableReadOperation<>), typeof(IRetryableWriteOperation<>) })
            {
                NullableFlag(Methods(type, "ExecuteAttempt").Single().ReturnParameter, 0).Should().Be(1, $"{type.Name}.ExecuteAttempt returns a bare TResult");
                NullableFlag(Methods(type, "ExecuteAttemptAsync").Single().ReturnParameter, 1).Should().Be(1, $"{type.Name}.ExecuteAttemptAsync returns Task<TResult>");
            }

            // E4: ElementDeserializer<TValue> stays bare (it returns default(TValue) for an absent element; callers that can see
            // that choose a nullable TValue)
            NullableFlag(Methods(typeof(ElementDeserializer<>), "Deserialize").Single().ReturnParameter, 0).Should().Be(1);

            // E2: the 1g BulkUnmixedWriteOperationBase narrows the now-nullable operation name (a legal narrowing)
            Property(typeof(IWriteOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(BulkUnmixedWriteOperationBase<InsertRequest>), "OperationName").ReadState.Should().Be(NullabilityState.NotNull);

            // E6/E17: the only flow attributes are [NotNullWhen(true)] on the private AreSessionsSupported and the
            // null-in/null-out [return: NotNullIfNotNull] on the one-argument CreateReadPreferenceDocument (its only product
            // caller, CommandWireProtocol, passes a non-null read preference into a non-null slot)
            FlowAttributes(Methods(typeof(ReadConcernHelper), "AreSessionsSupported").Single().GetParameters().Single()).Should().Equal("NotNullWhenAttribute(True)");
            var createReadPreferenceDocument = Methods(typeof(QueryHelper), "CreateReadPreferenceDocument");
            FlowAttributes(createReadPreferenceDocument.Single(m => m.GetParameters().Length == 1).ReturnParameter).Should().Equal("NotNullIfNotNullAttribute(readPreference)");
            FlowAttributes(createReadPreferenceDocument.Single(m => m.GetParameters().Length == 3).ReturnParameter).Should().BeEmpty();

            // the clocks: AdvanceOperationTime is non-null (OperationClock guards; the interface and NoOperationClock follow it)
            foreach (var type in new[] { typeof(IOperationClock), typeof(OperationClock), typeof(NoOperationClock) })
            {
                AssertParameters(Methods(type, "AdvanceOperationTime").Single());
            }

            // the guarded RetryabilityHelper.GetRetryDelayMs random and the exception predicates stay non-null
            AssertParameters(Methods(typeof(RetryabilityHelper), "GetRetryDelayMs").Single());
            AssertParameters(Methods(typeof(RetryabilityHelper), "IsRetryableReadException").Single());
        }

        [Fact]
        public void Task1_interface_parity()
        {
            // the interface is annotated (oblivious positions on both sides would compare equal)
            Property(typeof(IOperationClock), "OperationTime").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(IOperationClock), "AdvanceOperationTime").Single(), "newOperationTime").ReadState.Should().Be(NullabilityState.NotNull);

            AssertInterfaceParity(typeof(OperationClock), typeof(IOperationClock));
            AssertInterfaceParity(typeof(NoOperationClock), typeof(IOperationClock));
        }

        [Fact]
        public void Task1_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(IReadOperation<>)).Should().Be(1);
            AssertAsyncTwinParity(typeof(IWriteOperation<>)).Should().Be(1);
            AssertAsyncTwinParity(typeof(IExecutableInRetryableReadContext<>)).Should().Be(1);
            AssertAsyncTwinParity(typeof(IExecutableInRetryableWriteContext<>)).Should().Be(1);
            AssertAsyncTwinParity(typeof(IRetryableReadOperation<>)).Should().Be(1);
            AssertAsyncTwinParity(typeof(IRetryableWriteOperation<>)).Should().Be(1);
        }

        [Fact]
        public void Operation_clocks_start_without_an_operation_time()
        {
            new NoOperationClock().OperationTime.Should().BeNull();
            var clock = new NoOperationClock();
            clock.AdvanceOperationTime(new BsonTimestamp(1, 1));
            clock.OperationTime.Should().BeNull();

            var operationClock = new OperationClock();
            operationClock.OperationTime.Should().BeNull();
            operationClock.AdvanceOperationTime(new BsonTimestamp(2, 1));
            operationClock.AdvanceOperationTime(new BsonTimestamp(1, 1));
            operationClock.OperationTime.Should().Be(new BsonTimestamp(2, 1));
            Record.Exception(() => operationClock.AdvanceOperationTime(null)).Should().BeOfType<ArgumentNullException>();

            OperationClock.GreaterOperationTime(null, null).Should().BeNull();
            OperationClock.GreaterOperationTime(null, new BsonTimestamp(1, 1)).Should().Be(new BsonTimestamp(1, 1));
            OperationClock.GreaterOperationTime(new BsonTimestamp(1, 1), null).Should().Be(new BsonTimestamp(1, 1));
        }

        [Fact]
        public void WriteConcernHelper_returns_no_document_for_a_null_or_server_default_write_concern()
        {
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);

            WriteConcernHelper.GetEffectiveWriteConcern(operationContext, null).Should().BeNull();
            WriteConcernHelper.GetEffectiveWriteConcern(operationContext, WriteConcern.Acknowledged).Should().BeNull();
            WriteConcernHelper.GetEffectiveWriteConcern(operationContext, WriteConcern.WMajority).Should().Be(new BsonDocument("w", "majority"));
        }

        [Fact]
        public void ReadConcernHelper_returns_no_document_without_a_connection_description_that_supports_sessions()
        {
            // E6: CommandWireProtocol passes a null description during the handshake (D2); sessions are then unsupported
            var operationTime = new BsonTimestamp(5, 1);
            var plainSession = new Mock<ICoreSession>();
            var snapshotSession = new Mock<ICoreSession>();
            snapshotSession.SetupGet(s => s.IsSnapshot).Returns(true);
            snapshotSession.SetupGet(s => s.SnapshotTime).Returns(operationTime);
            var causalSession = new Mock<ICoreSession>();
            causalSession.SetupGet(s => s.IsCausallyConsistent).Returns(true);
            causalSession.SetupGet(s => s.OperationTime).Returns(operationTime);

            ReadConcernHelper.GetReadConcernForSnapshotSession(plainSession.Object, null).Should().BeNull();
            ReadConcernHelper.GetReadConcernForSnapshotSession(snapshotSession.Object, null).Should().BeNull();
            ReadConcernHelper.GetReadConcernForWriteCommand(causalSession.Object, null).Should().BeNull();
            ReadConcernHelper.GetReadConcernForCommand(causalSession.Object, null, ReadConcern.Default).Should().BeNull();
            ReadConcernHelper.GetReadConcernForCommand(plainSession.Object, null, ReadConcern.Majority).Should().Be(new BsonDocument("level", "majority"));

            // with a description that supports sessions: the narrowed snapshot branch and the causal afterClusterTime
            var description = CreateConnectionDescription(supportsSessions: true);
            ReadConcernHelper.GetReadConcernForSnapshotSession(plainSession.Object, description).Should().BeNull();
            ReadConcernHelper.GetReadConcernForSnapshotSession(snapshotSession.Object, description).Should().Be(new BsonDocument { { "level", "snapshot" }, { "atClusterTime", operationTime } });
            ReadConcernHelper.GetReadConcernForWriteCommand(causalSession.Object, description).Should().Be(new BsonDocument("afterClusterTime", operationTime));
            ReadConcernHelper.GetReadConcernForCommand(causalSession.Object, description, ReadConcern.Default).Should().Be(new BsonDocument("afterClusterTime", operationTime));
            ReadConcernHelper.GetReadConcernForCommand(plainSession.Object, CreateConnectionDescription(supportsSessions: false), ReadConcern.Default).Should().BeNull();

            // the first command of a transaction sends the transaction's read concern (CoreSession always fills it)
            var transactionSession = new Mock<ICoreSession>();
            transactionSession.SetupGet(s => s.IsInTransaction).Returns(true);
            transactionSession.SetupGet(s => s.CurrentTransaction).Returns(new CoreTransaction(1, new TransactionOptions(readConcern: ReadConcern.Majority)));
            ReadConcernHelper.GetReadConcernForFirstCommandInTransaction(transactionSession.Object, null).Should().Be(new BsonDocument("level", "majority"));
            ReadConcernHelper.GetReadConcernForCommand(transactionSession.Object, description, ReadConcern.Majority).Should().BeNull();
            ReadConcernHelper.GetReadConcernForWriteCommand(transactionSession.Object, description).Should().BeNull();
        }

        [Fact]
        public void QueryHelper_returns_no_read_preference_document_when_none_is_needed()
        {
            QueryHelper.CreateReadPreferenceDocument(null).Should().BeNull();
            QueryHelper.CreateReadPreferenceDocument(ServerType.ShardRouter, null, out var secondaryOk).Should().BeNull();
            secondaryOk.Should().BeFalse();
            QueryHelper.CreateReadPreferenceDocument(ServerType.ShardRouter, ReadPreference.Primary, out secondaryOk).Should().BeNull();
            secondaryOk.Should().BeFalse();
            QueryHelper.CreateReadPreferenceDocument(ServerType.ReplicaSetPrimary, ReadPreference.Secondary, out secondaryOk).Should().BeNull();
            secondaryOk.Should().BeTrue();
            QueryHelper.CreateReadPreferenceDocument(ServerType.ShardRouter, ReadPreference.SecondaryPreferred, out secondaryOk).Should().BeNull();
            secondaryOk.Should().BeTrue();

            // a non-null read preference always gives a document (null-in/null-out); absent tags, staleness and hedge are omitted
            QueryHelper.CreateReadPreferenceDocument(ReadPreference.Primary).Should().Be(new BsonDocument("mode", "primary"));
            var withStaleness = new ReadPreference(ReadPreferenceMode.Secondary, maxStaleness: TimeSpan.FromSeconds(90));
            QueryHelper.CreateReadPreferenceDocument(withStaleness).Should().Be(new BsonDocument { { "mode", "secondary" }, { "maxStalenessSeconds", 90 } });
            QueryHelper.CreateReadPreferenceDocument(ServerType.ShardRouter, withStaleness, out secondaryOk).Should().Be(new BsonDocument { { "mode", "secondary" }, { "maxStalenessSeconds", 90 } });
        }

        [Fact]
        public void ElementDeserializer_returns_default_for_an_absent_element_or_a_skipped_null()
        {
            var deserializer = new ElementDeserializer<BsonDocument>("x", BsonDocumentSerializer.Instance);
            var skippingNull = new ElementDeserializer<BsonDocument>("x", BsonDocumentSerializer.Instance, deserializeNull: false);

            Deserialize(deserializer, new BsonDocument()).Should().BeNull();
            Deserialize(deserializer, new BsonDocument("y", 1)).Should().BeNull();
            Deserialize(skippingNull, new BsonDocument("x", BsonNull.Value)).Should().BeNull();
            Deserialize(deserializer, new BsonDocument { { "y", 1 }, { "x", new BsonDocument("a", 1) }, { "z", 2 } }).Should().Be(new BsonDocument("a", 1));

            deserializer.Equals(null).Should().BeFalse();
            deserializer.Equals(new ElementDeserializer<BsonDocument>("x", BsonDocumentSerializer.Instance)).Should().BeTrue();
            deserializer.Equals(skippingNull).Should().BeFalse();
        }

        private static TValue Deserialize<TValue>(ElementDeserializer<TValue> deserializer, BsonDocument document)
        {
            using var reader = new BsonDocumentReader(document);
            var context = BsonDeserializationContext.CreateRoot(reader);
            return deserializer.Deserialize(context, new BsonDeserializationArgs { NominalType = typeof(TValue) });
        }

        private static ConnectionDescription CreateConnectionDescription(bool supportsSessions)
        {
            var hello = new BsonDocument { { "ok", 1 }, { "maxWireVersion", WireVersion.Server70 } };
            if (supportsSessions)
            {
                hello.Add("logicalSessionTimeoutMinutes", 30);
            }

            var serverId = new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017));
            return new ConnectionDescription(new ConnectionId(serverId), new HelloResult(hello));
        }

        // ---- Task 2: retryable contexts, executors and command-operation bases ----

        // every type declared in the 9 Task 2 files (RetryableWriteCommandOperationBase.cs also declares the private nested
        // CommandArgs, EndTransactionOperation.cs the abort and commit operations; compiler-generated closures are skipped)
        private static Type[] Task2Types() => new[]
        {
            typeof(RetryableReadContext), typeof(RetryableWriteContext), typeof(RetryableReadOperationExecutor),
            typeof(RetryableWriteOperationExecutor), typeof(CommandOperationBase<>), typeof(ReadCommandOperation<>),
            typeof(WriteCommandOperation<>), typeof(RetryableWriteCommandOperationBase),
            Nested(typeof(RetryableWriteCommandOperationBase), "CommandArgs"), typeof(EndTransactionOperation),
            typeof(AbortTransactionOperation), typeof(CommitTransactionOperation)
        };

        // the nullable reference positions: E7, the contexts' channel and channel source fields (null before server
        // selection, after a failed acquisition and after Dispose; the Channel/ChannelSource properties stay non-null), the
        // defaulted random and may-use-secondary criteria, the deprioritized servers (the first attempt passes null) and the
        // executors' UpdateServerList (the server is null when selection failed; the list starts null); the write executor's
        // defaulted criteria, its write concern chain (null means the server default) and the server ShouldRetry receives;
        // E15, the command operations' encoder settings (EndTransactionOperation passes its never-set settings), the read
        // command's two alternative command sources, the optional operation names, the end-transaction recovery token and
        // settings; E1a/E1c/E2/E3, the retryable write command's comment, write concern (ClientBulkWriteOperation assigns
        // options?.WriteConcern), operation name (the insert/update/delete commands return null), results (unacknowledged
        // writes expect no response) and post-write action, and the private CommandArgs filled after construction
        private static string[] Task2Nullable() => new[]
        {
            "RetryableReadContext._channel", "RetryableReadContext._channelSource", "RetryableReadContext..ctor(random)",
            "RetryableReadContext.SelectServer(deprioritizedServers)", "RetryableReadContext.SelectServerAsync(deprioritizedServers)",
            "RetryableWriteContext._channel", "RetryableWriteContext._channelSource", "RetryableWriteContext._mayUseSecondaryCriteria",
            "RetryableWriteContext.MayUseSecondaryCriteria", "RetryableWriteContext..ctor(random)", "RetryableWriteContext..ctor(mayUseSecondaryCriteria)",
            "RetryableWriteContext.SelectServer(deprioritizedServers)", "RetryableWriteContext.SelectServerAsync(deprioritizedServers)",
            "RetryableReadOperationExecutor.UpdateServerList(server)", "RetryableReadOperationExecutor.UpdateServerList(deprioritizedServers)",
            "RetryableReadOperationExecutor.UpdateServerList()",
            "RetryableWriteOperationExecutor.Execute(mayUseSecondary)", "RetryableWriteOperationExecutor.ExecuteAsync(mayUseSecondary)",
            "RetryableWriteOperationExecutor.ShouldRetry(server)", "RetryableWriteOperationExecutor.ShouldRetry(writeConcern)",
            "RetryableWriteOperationExecutor.AreRetriesAllowed(writeConcern)", "RetryableWriteOperationExecutor.IsOperationAcknowledged(writeConcern)",
            "RetryableWriteOperationExecutor.UpdateServerList(server)", "RetryableWriteOperationExecutor.UpdateServerList(deprioritizedServers)",
            "RetryableWriteOperationExecutor.UpdateServerList()",
            "CommandOperationBase`1._messageEncoderSettings", "CommandOperationBase`1.MessageEncoderSettings", "CommandOperationBase`1..ctor(messageEncoderSettings)",
            "ReadCommandOperation`1._operationName", "ReadCommandOperation`1._commandCreator", "ReadCommandOperation`1._command",
            "ReadCommandOperation`1.Command", "ReadCommandOperation`1.OperationName", "ReadCommandOperation`1..ctor(messageEncoderSettings)",
            "ReadCommandOperation`1..ctor(operationName)",
            "WriteCommandOperation`1._operationName", "WriteCommandOperation`1.OperationName", "WriteCommandOperation`1..ctor(messageEncoderSettings)",
            "WriteCommandOperation`1..ctor(operationName)",
            "RetryableWriteCommandOperationBase._comment", "RetryableWriteCommandOperationBase.Comment", "RetryableWriteCommandOperationBase._writeConcern",
            "RetryableWriteCommandOperationBase.WriteConcern", "RetryableWriteCommandOperationBase.OperationName", "RetryableWriteCommandOperationBase.Execute()",
            "RetryableWriteCommandOperationBase.ExecuteAttempt()", "RetryableWriteCommandOperationBase.GetPostWriteAction()",
            "CommandArgs.Command", "CommandArgs.CommandPayloads", "CommandArgs.PostWriteAction", "CommandArgs.MessageEncoderSettings",
            "EndTransactionOperation._messageEncoderSettings", "EndTransactionOperation.MessageEncoderSettings", "EndTransactionOperation._recoveryToken",
            "EndTransactionOperation..ctor(recoveryToken)", "AbortTransactionOperation..ctor(recoveryToken)", "CommitTransactionOperation..ctor(recoveryToken)"
        };

        // nested nullable positions: E3, the Task<BsonDocument?> results of the retryable write command (both ExecuteAsync
        // overloads and ExecuteAttemptAsync)
        private static readonly string[] __task2NullableNested =
        {
            "RetryableWriteCommandOperationBase.ExecuteAsync() nested BsonDocument is Nullable",
            "RetryableWriteCommandOperationBase.ExecuteAsync() nested BsonDocument is Nullable",
            "RetryableWriteCommandOperationBase.ExecuteAttemptAsync() nested BsonDocument is Nullable"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var nullable = Task2Nullable();
            nullable.Should().HaveCount(57).And.OnlyHaveUniqueItems(); // contexts 13, executors 12, command bases 14, retryable write command 12, end transaction 6

            var failures = new List<string>();
            var visited = SweepAll(Task2Types(), nullable, failures);

            failures.Should().BeEquivalentTo(__task2NullableNested);
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(274); // every reference position of the 12 types (independent of the annotations), counted by hand:
            // RetryableReadContext 21, RetryableWriteContext 24, RetryableReadOperationExecutor 15, RetryableWriteOperationExecutor 36,
            // CommandOperationBase 27, ReadCommandOperation 30, WriteCommandOperation 16, RetryableWriteCommandOperationBase 41,
            // CommandArgs 4, EndTransactionOperation 33, AbortTransactionOperation 7, CommitTransactionOperation 20
        }

        [Fact]
        public void Task2_pins()
        {
            // E3: RetryableWriteCommandOperationBase implements IWriteOperation<BsonDocument?> and IRetryableWriteOperation<BsonDocument?>
            // (and through it IExecutableInRetryableWriteContext<BsonDocument?>): raw flag 2 on the type argument of each InterfaceImpl
            foreach (var @interface in new[] { typeof(IWriteOperation<>), typeof(IRetryableWriteOperation<>), typeof(IExecutableInRetryableWriteContext<>) })
            {
                InterfaceImplNullableFlag(typeof(RetryableWriteCommandOperationBase), @interface, 1).Should().Be(2, $"RetryableWriteCommandOperationBase : {@interface.Name}<BsonDocument?>");
            }

            // EndTransactionOperation's results are non-null (its WriteCommandOperation always reads the reply): BsonDocument stays non-null
            foreach (var @interface in new[] { typeof(IRetryableWriteOperation<>), typeof(IExecutableInRetryableWriteContext<>) })
            {
                InterfaceImplNullableFlag(typeof(EndTransactionOperation), @interface, 1).Should().Be(1, $"EndTransactionOperation : {@interface.Name}<BsonDocument>");
            }

            // E3: CommandOperationBase<T>.ExecuteProtocol(Async) return a bare TCommandResult (CommandResponseHandling.Return
            // always reads the reply), Task<TCommandResult> too
            foreach (var method in Methods(typeof(CommandOperationBase<>), "ExecuteProtocol"))
            {
                NullableFlag(method.ReturnParameter, 0).Should().Be(1, "ExecuteProtocol returns a bare TCommandResult");
            }

            foreach (var method in Methods(typeof(CommandOperationBase<>), "ExecuteProtocolAsync"))
            {
                NullableFlag(method.ReturnParameter, 1).Should().Be(1, "ExecuteProtocolAsync returns Task<TCommandResult>");
            }

            // and the command operations forward it bare (TResult stays bare on the operation interfaces, E2)
            foreach (var type in new[] { typeof(ReadCommandOperation<>), typeof(WriteCommandOperation<>) })
            {
                foreach (var method in Methods(type, "Execute"))
                {
                    NullableFlag(method.ReturnParameter, 0).Should().Be(1, $"{type.Name}.Execute returns a bare TCommandResult");
                }

                foreach (var method in Methods(type, "ExecuteAsync"))
                {
                    NullableFlag(method.ReturnParameter, 1).Should().Be(1, $"{type.Name}.ExecuteAsync returns Task<TCommandResult>");
                }
            }

            // E7: the contexts' Channel/ChannelSource stay non-null (4 hybrid getter !) and their guarded binding too
            foreach (var type in new[] { typeof(RetryableReadContext), typeof(RetryableWriteContext) })
            {
                Property(type, "Channel").ReadState.Should().Be(NullabilityState.NotNull);
                Property(type, "ChannelSource").ReadState.Should().Be(NullabilityState.NotNull);
                Property(type, "Binding").ReadState.Should().Be(NullabilityState.NotNull);
                AssertParameters(type.GetConstructors().Single(), type == typeof(RetryableReadContext) ? new[] { "random" } : new[] { "random", "mayUseSecondaryCriteria" });
            }

            // the guarded end-transaction write concern stays non-null (a legal narrowing of IRetryableWriteOperation.WriteConcern)
            Property(typeof(EndTransactionOperation), "WriteConcern").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IRetryableWriteOperation<>), "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable);
            // no flow attribute anywhere in the 9 files
            foreach (var type in Task2Types())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)))
                {
                    foreach (var parameter in method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>()))
                    {
                        FlowAttributes(parameter).Should().BeEmpty($"{type.Name}.{method.Name} {parameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void Task2_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Property(typeof(IReadOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IWriteOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);

            AssertInterfaceParity(typeof(ReadCommandOperation<BsonDocument>), typeof(IReadOperation<BsonDocument>));
            AssertInterfaceParity(typeof(ReadCommandOperation<BsonDocument>), typeof(IRetryableReadOperation<BsonDocument>));
            AssertInterfaceParity(typeof(ReadCommandOperation<BsonDocument>), typeof(IExecutableInRetryableReadContext<BsonDocument>));
            AssertInterfaceParity(typeof(WriteCommandOperation<BsonDocument>), typeof(IWriteOperation<BsonDocument>));
            // the guarded end-transaction write concern narrows the interface's nullable one
            AssertInterfaceParityWithNarrowedResults(typeof(EndTransactionOperation), typeof(IRetryableWriteOperation<BsonDocument>), "get_WriteConcern");
            AssertInterfaceParity(typeof(EndTransactionOperation), typeof(IExecutableInRetryableWriteContext<BsonDocument>));
        }

        [Fact]
        public void Task2_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(RetryableReadContext)).Should().Be(2); // SelectServer, AcquireChannel
            AssertAsyncTwinParity(typeof(RetryableWriteContext)).Should().Be(2);
            AssertAsyncTwinParity(typeof(RetryableReadOperationExecutor)).Should().Be(1); // Execute
            AssertAsyncTwinParity(typeof(RetryableWriteOperationExecutor)).Should().Be(2); // Execute (binding), Execute (context)
            AssertAsyncTwinParity(typeof(CommandOperationBase<>)).Should().Be(2); // ExecuteProtocol (channel), ExecuteProtocol (channel source)
            AssertAsyncTwinParity(typeof(ReadCommandOperation<>)).Should().Be(3); // Execute (binding), Execute (context), ExecuteAttempt
            AssertAsyncTwinParity(typeof(WriteCommandOperation<>)).Should().Be(1); // Execute
            AssertAsyncTwinParity(typeof(RetryableWriteCommandOperationBase)).Should().Be(3); // Execute (binding), Execute (context), ExecuteAttempt
            AssertAsyncTwinParity(typeof(EndTransactionOperation)).Should().Be(2); // Execute, ExecuteAttempt
            AssertAsyncTwinParity(typeof(AbortTransactionOperation)).Should().Be(0);
            AssertAsyncTwinParity(typeof(CommitTransactionOperation)).Should().Be(1); // ExecuteAttempt
            AssertAsyncTwinParity(Nested(typeof(RetryableWriteCommandOperationBase), "CommandArgs")).Should().Be(0);
        }

        [Fact]
        public void WriteCommandOperation_read_preference_setter_rejects_null()
        {
            // E1b: the guarded setter stays non-null (guard wins); the default is Primary
            var operation = new WriteCommandOperation<BsonDocument>(DatabaseNamespace.Admin, new BsonDocument("ping", 1), BsonDocumentSerializer.Instance, messageEncoderSettings: null);
            operation.ReadPreference.Should().Be(ReadPreference.Primary);
            operation.OperationName.Should().BeNull();
            operation.MessageEncoderSettings.Should().BeNull();
            Record.Exception(() => operation.ReadPreference = null).Should().BeOfType<ArgumentNullException>();
            Property(typeof(WriteCommandOperation<>), "ReadPreference").WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Retryable_contexts_have_no_channel_before_server_selection_and_after_a_failed_selection()
        {
            // E7, the exception half of the getters' hybrid !: null before selection and after a failed selection, as before
            var readBinding = new Mock<IReadBinding>();
            readBinding.Setup(b => b.GetReadChannelSource(It.IsAny<OperationContext>(), It.IsAny<IReadOnlyCollection<ServerDescription>>())).Throws(new TimeoutException());
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);

            var readContext = new RetryableReadContext(readBinding.Object, retryRequested: true, maxAdaptiveRetries: 2, enableOverloadRetargeting: false);
            try
            {
                readContext.Channel.Should().BeNull();
                readContext.ChannelSource.Should().BeNull();
                readContext.Random.Should().BeSameAs(DefaultRandom.Instance);
                Record.Exception(() => readContext.AcquireChannel(operationContext)).Should().BeOfType<InvalidOperationException>();
                Record.Exception(() => readContext.SelectServer(operationContext, deprioritizedServers: null)).Should().BeOfType<TimeoutException>();
                readContext.Channel.Should().BeNull();
                readContext.ChannelSource.Should().BeNull();
            }
            finally
            {
                readContext.Dispose();
            }

            readContext.Dispose(); // idempotent
            readContext.ChannelSource.Should().BeNull();

            var writeBinding = new Mock<IWriteBinding>();
            var writeContext = new RetryableWriteContext(writeBinding.Object, retryRequested: true, maxAdaptiveRetries: 2, enableOverloadRetargeting: false);
            try
            {
                writeContext.Channel.Should().BeNull();
                writeContext.ChannelSource.Should().BeNull();
                writeContext.MayUseSecondaryCriteria.Should().BeNull();
                writeContext.Random.Should().BeSameAs(DefaultRandom.Instance);
            }
            finally
            {
                writeContext.Dispose();
            }
        }

        [Fact]
        public void Executors_UpdateServerList_tolerates_a_null_server_and_a_null_list()
        {
            // a failed selection leaves the server null; the list starts null and stays null when nothing is deprioritized
            foreach (var executor in new[] { typeof(RetryableReadOperationExecutor), typeof(RetryableWriteOperationExecutor) })
            {
                var updateServerList = Methods(executor, "UpdateServerList").Single();
                updateServerList.Invoke(null, new object[] { null, null, new TimeoutException(), true }).Should().BeNull();
                var existing = new HashSet<ServerDescription>();
                updateServerList.Invoke(null, new object[] { null, existing, new TimeoutException(), true }).Should().BeSameAs(existing);
            }

            // a null write concern means the server default, which is acknowledged
            var isOperationAcknowledged = Methods(typeof(RetryableWriteOperationExecutor), "IsOperationAcknowledged").Single();
            isOperationAcknowledged.Invoke(null, new object[] { null }).Should().Be(true);
            isOperationAcknowledged.Invoke(null, new object[] { WriteConcern.Unacknowledged }).Should().Be(false);
        }

        [Fact]
        public void End_transaction_operations_have_no_encoder_settings_and_omit_a_null_recovery_token()
        {
            // E15: product code never sets MessageEncoderSettings; the short constructors pass a null recovery token
            new CommitTransactionOperation(null, WriteConcern.Acknowledged).MessageEncoderSettings.Should().BeNull();
            new AbortTransactionOperation(WriteConcern.Acknowledged).MessageEncoderSettings.Should().BeNull();

            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var createCommand = typeof(EndTransactionOperation).GetMethod("CreateCommand", BindingFlags.NonPublic | BindingFlags.Instance);

            createCommand.Invoke(new AbortTransactionOperation(WriteConcern.Acknowledged), new object[] { operationContext, WriteConcern.Acknowledged })
                .Should().Be(new BsonDocument("abortTransaction", 1));
            createCommand.Invoke(new AbortTransactionOperation(null, WriteConcern.WMajority), new object[] { operationContext, WriteConcern.WMajority })
                .Should().Be(new BsonDocument { { "abortTransaction", 1 }, { "writeConcern", new BsonDocument("w", "majority") } });
            var recoveryToken = new BsonDocument("id", 1);
            createCommand.Invoke(new CommitTransactionOperation(recoveryToken, WriteConcern.Acknowledged), new object[] { operationContext, WriteConcern.Acknowledged })
                .Should().Be(new BsonDocument { { "commitTransaction", 1 }, { "recoveryToken", recoveryToken } });
        }

        [Fact]
        public void Command_operations_report_their_optional_members_as_null()
        {
            // E15: a read command created from a command creator has no command document; without a name the operation name is null
            var creator = new Mock<ICommandCreator>();
            var fromCreator = new ReadCommandOperation<BsonDocument>(DatabaseNamespace.Admin, creator.Object, BsonDocumentSerializer.Instance, messageEncoderSettings: null);
            fromCreator.Command.Should().BeNull();
            fromCreator.OperationName.Should().BeNull();
            fromCreator.MessageEncoderSettings.Should().BeNull();
            new ReadCommandOperation<BsonDocument>(DatabaseNamespace.Admin, new BsonDocument("ping", 1), BsonDocumentSerializer.Instance, new MessageEncoderSettings(), "ping")
                .OperationName.Should().Be("ping");

            // E1c/E2: the retryable write commands start with an acknowledged write concern and no comment, and the
            // insert/update/delete commands report no operation name (the E2 premise of the abstract string? OperationName)
            var insert = new RetryableInsertCommandOperation<BsonDocument>(new CollectionNamespace("d", "c"), new BatchableSource<BsonDocument>(new List<BsonDocument>()), BsonDocumentSerializer.Instance, new MessageEncoderSettings());
            insert.WriteConcern.Should().Be(WriteConcern.Acknowledged);
            insert.Comment.Should().BeNull();
            insert.OperationName.Should().BeNull();
            insert.WriteConcern = null;
            insert.WriteConcern.Should().BeNull();
        }

        // ---- Task 3: cursors, enumerators and adapters ----

        // every type declared in the 6 Task 3 files (compiler-generated closures and async state machines are skipped)
        private static Type[] Task3Types() => new[]
        {
            typeof(AsyncCursor<>), typeof(AsyncCursorEnumerator<>), typeof(AsyncCursorEnumerableOneTimeAdapter<>),
            typeof(AsyncCursorSourceEnumerableAdapter<>), typeof(AsyncCursorSourceEnumerator<>), typeof(CursorBatchDeserializationHelper)
        };

        // the nullable reference positions: E8, the cursor's batches (the first batch is consumed by the first MoveNext,
        // the current batch is null before it and after the last one), its channel source and session (released as soon as
        // the server cursor is closed), its comment (ClientBulkWriteOperation passes none), its post-batch resume token (the
        // short constructor passes none) and its encoder settings (every reader tolerates null), the enumerators' batch and
        // cursor enumerators (null before the first MoveNext and after the last), the non-generic IEnumerator.Current (the BCL
        // object? shape), and the batch helper's encoder settings (tested for null)
        private static string[] Task3Nullable() => new[]
        {
            "AsyncCursor`1._session", "AsyncCursor`1._channelSource", "AsyncCursor`1._comment", "AsyncCursor`1._currentBatch",
            "AsyncCursor`1._firstBatch", "AsyncCursor`1._messageEncoderSettings", "AsyncCursor`1._postBatchResumeToken",
            "AsyncCursor`1.PostBatchResumeToken", "AsyncCursor`1..ctor(comment)", "AsyncCursor`1..ctor(postBatchResumeToken)",
            "AsyncCursor`1..ctor(messageEncoderSettings)",
            "AsyncCursorEnumerator`1._batchEnumerator", "AsyncCursorEnumerator`1.System.Collections.IEnumerator.Current",
            "AsyncCursorEnumerator`1.System.Collections.IEnumerator.get_Current()",
            "AsyncCursorSourceEnumerator`1._cursorEnumerator",
            "CursorBatchDeserializationHelper.DeserializeBatch(messageEncoderSettings)"
        };

        [Fact]
        public void Task3_reflection_sweep()
        {
            var nullable = Task3Nullable();
            nullable.Should().HaveCount(16).And.OnlyHaveUniqueItems(); // cursor 11, enumerators 4, batch helper 1

            var failures = new List<string>();
            var visited = SweepAll(Task3Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(76); // every reference position of the 6 types (independent of the annotations), counted by hand:
            // AsyncCursor 54 (10 fields, 2 properties, 7 + 8 constructor parameters, 27 method positions; CursorBatch<T> is a
            // struct), AsyncCursorEnumerator 5, AsyncCursorEnumerableOneTimeAdapter 5, AsyncCursorSourceEnumerableAdapter 5,
            // AsyncCursorSourceEnumerator 3, CursorBatchDeserializationHelper 4
        }

        [Fact]
        public void Task3_pins()
        {
            // the cursor and enumerator types carry their caller's TDocument: bare on every interface they implement
            foreach (var (type, @interface) in new[]
            {
                (typeof(AsyncCursor<>), typeof(IAsyncCursor<>)), (typeof(AsyncCursorEnumerator<>), typeof(IEnumerator<>)),
                (typeof(AsyncCursorEnumerator<>), typeof(IAsyncEnumerator<>)), (typeof(AsyncCursorSourceEnumerator<>), typeof(IAsyncEnumerator<>)),
                (typeof(AsyncCursorEnumerableOneTimeAdapter<>), typeof(IEnumerable<>)), (typeof(AsyncCursorEnumerableOneTimeAdapter<>), typeof(IAsyncEnumerable<>)),
                (typeof(AsyncCursorSourceEnumerableAdapter<>), typeof(IEnumerable<>)), (typeof(AsyncCursorSourceEnumerableAdapter<>), typeof(IAsyncEnumerable<>))
            })
            {
                InterfaceImplNullableFlag(type, @interface, 1).Should().Be(1, $"{type.Name} : {@interface.Name}<TDocument>");
            }

            // E8: AsyncCursor<T>.Current is a non-null IEnumerable<TDocument> (the 1e interface shape, with a pass-through !) and
            // the enumerators' Current a bare TDocument; the batch helper returns a non-null List<TDocument>
            var current = typeof(AsyncCursor<>).GetProperty("Current");
            NullableFlag(current, 0).Should().Be(1, "AsyncCursor.Current is IEnumerable<TDocument>");
            NullableFlag(current, 1).Should().Be(1, "AsyncCursor.Current carries a bare TDocument");
            NullableFlag(typeof(AsyncCursorEnumerator<>).GetProperty("Current"), 0).Should().Be(1, "AsyncCursorEnumerator.Current is a bare TDocument");
            NullableFlag(typeof(AsyncCursorSourceEnumerator<>).GetProperty("Current"), 0).Should().Be(1, "AsyncCursorSourceEnumerator.Current is a bare TDocument");
            var deserializeBatch = Methods(typeof(CursorBatchDeserializationHelper), "DeserializeBatch").Single();
            NullableFlag(deserializeBatch.ReturnParameter, 0).Should().Be(1, "DeserializeBatch returns a List<TDocument>");
            NullableFlag(deserializeBatch.ReturnParameter, 1).Should().Be(1, "DeserializeBatch returns a List<TDocument>");

            // the guarded (or, for the channel source, creator-evidenced) cursor inputs stay non-null on both constructors
            foreach (var constructor in typeof(AsyncCursor<>).GetConstructors())
            {
                AssertParameters(constructor, constructor.GetParameters().Any(p => p.Name == "postBatchResumeToken") ? new[] { "comment", "postBatchResumeToken", "messageEncoderSettings" } : new[] { "comment", "messageEncoderSettings" });
            }

            // no flow attribute anywhere in the 6 files
            foreach (var type in Task3Types())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)))
                {
                    foreach (var parameter in method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>()))
                    {
                        FlowAttributes(parameter).Should().BeEmpty($"{type.Name}.{method.Name} {parameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void Task3_interface_parity()
        {
            // the 1e cursor interfaces are annotated (oblivious positions on both sides would compare equal)
            Property(typeof(ICursorBatchInfo), "PostBatchResumeToken").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IAsyncCursor<>), "Current").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IAsyncCursor<>), "MoveNextAsync").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            AssertInterfaceParity(typeof(AsyncCursor<BsonDocument>), typeof(IAsyncCursor<BsonDocument>));
            AssertInterfaceParity(typeof(AsyncCursor<BsonDocument>), typeof(ICursorBatchInfo));
            // IAsyncCursor<T>.Current is declared with the interface's type parameter, which the parity helper skips: compare it here
            Property(typeof(AsyncCursor<>), "Current").ReadState.Should().Be(NullabilityState.NotNull);

            // The enumerators and adapters implement BCL interfaces (IEnumerator<T>, IEnumerator, IAsyncEnumerator<T>,
            // IEnumerable<T>, IAsyncEnumerable<T>). CoreLib does carry nullable metadata; only the non-generic
            // IEnumerator.Current reads Unknown through NullabilityInfoContext, so parity is not asserted through the helper. The
            // compiler checks it against the annotated net6.0+ reference assemblies (CS8766/CS8767 otherwise); the shapes
            // are pinned by the sweep (object? IEnumerator.Current), by the raw flags in Task3_pins (bare TDocument Current) and
            // by the compiler.
            Property(typeof(AsyncCursorEnumerator<>), "System.Collections.IEnumerator.Current").ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Task3_async_twin_parity()
        {
            // Dispose, ExecuteGetMoreCommand, ExecuteKillCursorsCommand, CloseIfNotAlreadyClosedFromDispose, GetNextBatch,
            // KillCursors (MoveNext, Close and CloseIfNotAlreadyClosed take only a CancellationToken on both twins)
            AssertAsyncTwinParity(typeof(AsyncCursor<>)).Should().Be(6);
            AssertAsyncTwinParity(typeof(AsyncCursorEnumerator<>)).Should().Be(2); // MoveNext, Dispose
            AssertAsyncTwinParity(typeof(AsyncCursorSourceEnumerator<>)).Should().Be(0);
            AssertAsyncTwinParity(typeof(AsyncCursorEnumerableOneTimeAdapter<>)).Should().Be(0);
            AssertAsyncTwinParity(typeof(AsyncCursorSourceEnumerableAdapter<>)).Should().Be(0);
            AssertAsyncTwinParity(typeof(CursorBatchDeserializationHelper)).Should().Be(0);
        }

        private static AsyncCursor<BsonDocument> CreateClosedServerCursor(IChannelSource channelSource, ICoreSessionHandle session, BsonDocument document) =>
            new AsyncCursor<BsonDocument>(
                channelSource,
                session,
                new CollectionNamespace("d", "c"),
                comment: null,
                new List<BsonDocument> { document },
                cursorId: 0,
                batchSize: null,
                limit: null,
                BsonDocumentSerializer.Instance,
                messageEncoderSettings: null,
                maxTime: null,
                retryRequested: false,
                maxAdaptiveRetries: 2,
                enableOverloadRetargeting: false);

        [Fact]
        public async Task AsyncCursor_yields_a_closed_server_cursors_first_batch_without_a_channel_request()
        {
            // E8: with cursor id 0 the constructor releases the channel source and the session, the first batch is all there
            // is, and Current is null before the first MoveNext and after MoveNext returned false (the pass-through !)
            foreach (var async in new[] { false, true })
            {
                var channelSource = new Mock<IChannelSource>();
                var session = new Mock<ICoreSessionHandle>();
                var document = new BsonDocument("x", 1);
                var cursor = CreateClosedServerCursor(channelSource.Object, session.Object, document);
                try
                {
                    cursor.Current.Should().BeNull();
                    cursor.PostBatchResumeToken.Should().BeNull(); // the short constructor passes no post-batch resume token
                    (async ? await cursor.MoveNextAsync(CancellationToken.None) : cursor.MoveNext(CancellationToken.None)).Should().BeTrue();
                    cursor.Current.Should().Equal(document);
                    (async ? await cursor.MoveNextAsync(CancellationToken.None) : cursor.MoveNext(CancellationToken.None)).Should().BeFalse();
                    cursor.Current.Should().BeNull();
                }
                finally
                {
                    if (async)
                    {
                        await cursor.DisposeAsync();
                    }
                    else
                    {
                        cursor.Dispose();
                    }
                }

                channelSource.Verify(s => s.Dispose(), Times.Once);
                session.Verify(s => s.Dispose(), Times.Once);
                channelSource.Verify(s => s.GetChannel(It.IsAny<OperationContext>()), Times.Never);
                channelSource.Verify(s => s.GetChannelAsync(It.IsAny<OperationContext>()), Times.Never);
                Record.Exception(() => cursor.Current).Should().BeOfType<ObjectDisposedException>();
            }
        }

        [Fact]
        public async Task Cursor_enumerators_enumerate_the_cursor_and_report_their_state()
        {
            // AsyncCursorEnumerator: the batch enumerator is null before the first MoveNext and after the last
            var document = new BsonDocument("x", 1);
            var cursor = CreateClosedServerCursor(Mock.Of<IChannelSource>(), Mock.Of<ICoreSessionHandle>(), document);
            var enumerator = new AsyncCursorEnumerator<BsonDocument>(cursor, default);
            try
            {
                Record.Exception(() => enumerator.Current).Should().BeOfType<InvalidOperationException>();
                enumerator.MoveNext().Should().BeTrue();
                enumerator.Current.Should().Be(document);
                ((System.Collections.IEnumerator)enumerator).Current.Should().Be(document);
                enumerator.MoveNext().Should().BeFalse();
                Record.Exception(() => enumerator.Current).Should().BeOfType<InvalidOperationException>();
            }
            finally
            {
                enumerator.Dispose();
            }

            Record.Exception(() => cursor.Current).Should().BeOfType<ObjectDisposedException>(); // the enumerator disposed the cursor

            // AsyncCursorSourceEnumerator: no cursor enumerator before the first MoveNextAsync
            var source = new Mock<IAsyncCursorSource<BsonDocument>>();
            source.Setup(s => s.ToCursorAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => CreateClosedServerCursor(Mock.Of<IChannelSource>(), Mock.Of<ICoreSessionHandle>(), document));
            var sourceEnumerator = new AsyncCursorSourceEnumerator<BsonDocument>(source.Object, default);
            try
            {
                Record.Exception(() => sourceEnumerator.Current).Should().BeOfType<InvalidOperationException>();
                (await sourceEnumerator.MoveNextAsync()).Should().BeTrue();
                sourceEnumerator.Current.Should().Be(document);
                (await sourceEnumerator.MoveNextAsync()).Should().BeFalse();
            }
            finally
            {
                await sourceEnumerator.DisposeAsync();
            }

            await sourceEnumerator.DisposeAsync(); // idempotent
        }

        [Fact]
        public void CursorBatchDeserializationHelper_accepts_null_encoder_settings()
        {
            // the helper tests the settings for null and then reads the batch with the default reader settings
            using var rawDocument = new RawBsonDocument(BsonDocument.Parse("{ batch : [ { a : 1 }, { b : 2 } ] }").ToBson());
            using var batch = (RawBsonArray)rawDocument["batch"];

            var documents = CursorBatchDeserializationHelper.DeserializeBatch(batch, BsonDocumentSerializer.Instance, messageEncoderSettings: null);

            documents.Should().Equal(BsonDocument.Parse("{ a : 1 }"), BsonDocument.Parse("{ b : 2 }"));
        }

        // ---- Task 4: read operations (find, count, distinct, list, map-reduce) ----

        // the three obsolete map-reduce types are reached by name, so the test needs no CS0618 suppression
        private static Type MapReduceType(string name) =>
            typeof(FindOperation<>).Assembly.GetType("MongoDB.Driver.Core.Operations." + name, throwOnError: true);

        // every type declared in the 12 Task 4 files (DistinctOperation.cs also declares the private nested DistinctResult and
        // DistinctResultDeserializer; compiler-generated closures and async state machines are skipped)
        private static Type[] Task4Types() => new[]
        {
            typeof(FindOperation<>), typeof(CountOperation), typeof(CountDocumentsOperation), typeof(EstimatedDocumentCountOperation),
            typeof(DistinctOperation<>), Nested(typeof(DistinctOperation<>), "DistinctResult"), Nested(typeof(DistinctOperation<>), "DistinctResultDeserializer"),
            typeof(ListCollectionsOperation), typeof(ListDatabasesOperation), typeof(ListIndexesOperation), typeof(ListIndexesUsingCommandOperation),
            MapReduceType("MapReduceOperationBase"), MapReduceType("MapReduceOperation`1"), MapReduceType("MapReduceOutputToCollectionOperation")
        };

        // the nullable reference positions: E1a, the optional settable members and their backing fields (unguarded setters,
        // left null by every constructor; the commands add them only when they are not null, the cursors take a nullable
        // comment, the count operations forward them into nullable members); E14, the distinct reply's absent atClusterTime
        // (only snapshot reads send one) and values (an ArraySerializer result, null for BSON null or a missing element) and
        // its deserializer's Equals(object?); P3, the encoder settings of the three list operations that do not guard them (they
        // only forward them into ReadCommandOperation and AsyncCursor, which accept null); and the write concern of the map-reduce
        // output operation (unguarded, no initializer; IRetryableWriteOperation.WriteConcern treats null as the server default)
        private static string[] Task4Nullable() => new[]
        {
            "FindOperation`1._collation", "FindOperation`1._comment", "FindOperation`1._filter", "FindOperation`1._hint", "FindOperation`1._let",
            "FindOperation`1._max", "FindOperation`1._min", "FindOperation`1._projection", "FindOperation`1._sort",
            "FindOperation`1.Collation", "FindOperation`1.Comment", "FindOperation`1.Filter", "FindOperation`1.Hint", "FindOperation`1.Let",
            "FindOperation`1.Max", "FindOperation`1.Min", "FindOperation`1.Projection", "FindOperation`1.Sort",
            "CountOperation._collation", "CountOperation._comment", "CountOperation._filter", "CountOperation._hint",
            "CountOperation.Collation", "CountOperation.Comment", "CountOperation.Filter", "CountOperation.Hint",
            "CountDocumentsOperation._collation", "CountDocumentsOperation._comment", "CountDocumentsOperation._filter", "CountDocumentsOperation._hint",
            "CountDocumentsOperation.Collation", "CountDocumentsOperation.Comment", "CountDocumentsOperation.Filter", "CountDocumentsOperation.Hint",
            "EstimatedDocumentCountOperation._comment", "EstimatedDocumentCountOperation.Comment",
            "DistinctOperation`1._collation", "DistinctOperation`1._comment", "DistinctOperation`1._filter",
            "DistinctOperation`1.Collation", "DistinctOperation`1.Comment", "DistinctOperation`1.Filter",
            "DistinctResult.AtClusterTime", "DistinctResult.Values", "DistinctResultDeserializer.Equals(obj)",
            "ListCollectionsOperation._comment", "ListCollectionsOperation._filter", "ListCollectionsOperation.Comment", "ListCollectionsOperation.Filter",
            "ListDatabasesOperation._comment", "ListDatabasesOperation._filter", "ListDatabasesOperation.Comment", "ListDatabasesOperation.Filter",
            "ListDatabasesOperation._messageEncoderSettings", "ListDatabasesOperation.MessageEncoderSettings", "ListDatabasesOperation..ctor(messageEncoderSettings)",
            "ListIndexesOperation._comment", "ListIndexesOperation.Comment",
            "ListIndexesOperation._messageEncoderSettings", "ListIndexesOperation.MessageEncoderSettings", "ListIndexesOperation..ctor(messageEncoderSettings)",
            "ListIndexesUsingCommandOperation._comment", "ListIndexesUsingCommandOperation.Comment",
            "ListIndexesUsingCommandOperation._messageEncoderSettings", "ListIndexesUsingCommandOperation.MessageEncoderSettings",
            "ListIndexesUsingCommandOperation..ctor(messageEncoderSettings)",
            "MapReduceOperationBase._collation", "MapReduceOperationBase._filter", "MapReduceOperationBase._finalizeFunction",
            "MapReduceOperationBase._scope", "MapReduceOperationBase._sort",
            "MapReduceOperationBase.Collation", "MapReduceOperationBase.Filter", "MapReduceOperationBase.FinalizeFunction",
            "MapReduceOperationBase.Scope", "MapReduceOperationBase.Sort",
            "MapReduceOutputToCollectionOperation._writeConcern", "MapReduceOutputToCollectionOperation.WriteConcern"
        };

        // nested nullable position: E4, the map-reduce command operation reads a TResult[]? (ElementDeserializer<TResult[]?> over
        // the ArraySerializer, which maps a missing or null results element to null)
        private static readonly string[] __task4NullableNested =
        {
            "MapReduceOperation`1.CreateOperation() nested TResult[] is Nullable"
        };

        [Fact]
        public void Task4_reflection_sweep()
        {
            var nullable = Task4Nullable();
            nullable.Should().HaveCount(78).And.OnlyHaveUniqueItems(); // find 18, counts 18, distinct 9, lists 21, map-reduce 12

            var failures = new List<string>();
            var visited = SweepAll(Task4Types(), nullable, failures);

            failures.Should().BeEquivalentTo(__task4NullableNested);
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(342); // every reference position of the 14 types (independent of the annotations), counted by hand:
            // FindOperation 53 (14 fields, 14 properties, 3 constructor parameters, 22 method positions; CursorBatch<T> is a struct),
            // CountOperation 32, CountDocumentsOperation 25, EstimatedDocumentCountOperation 17, DistinctOperation 32, DistinctResult 2,
            // DistinctResultDeserializer 5, ListCollectionsOperation 29, ListDatabasesOperation 18, ListIndexesOperation 16,
            // ListIndexesUsingCommandOperation 28, MapReduceOperationBase 26, MapReduceOperation 23, MapReduceOutputToCollectionOperation 36
        }

        [Fact]
        public void Task4_pins()
        {
            // the read operations carry their caller's TDocument/TValue/TResult: IAsyncCursor<T> (non-null) over a bare T
            foreach (var type in new[] { typeof(FindOperation<>), typeof(DistinctOperation<>), MapReduceType("MapReduceOperation`1") })
            {
                InterfaceImplNullableFlag(type, typeof(IReadOperation<>), 1).Should().Be(1, $"{type.Name} : IReadOperation<IAsyncCursor<T>>");
                InterfaceImplNullableFlag(type, typeof(IReadOperation<>), 2).Should().Be(1, $"{type.Name} : IReadOperation<IAsyncCursor<T>> over a bare T");
            }

            InterfaceImplNullableFlag(typeof(FindOperation<>), typeof(IExecutableInRetryableReadContext<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(FindOperation<>), typeof(IExecutableInRetryableReadContext<>), 2).Should().Be(1);
            // the list operations return an IAsyncCursor<BsonDocument> (non-null over a non-null BsonDocument)
            foreach (var type in new[] { typeof(ListCollectionsOperation), typeof(ListDatabasesOperation), typeof(ListIndexesOperation), typeof(ListIndexesUsingCommandOperation) })
            {
                InterfaceImplNullableFlag(type, typeof(IReadOperation<>), 1).Should().Be(1, $"{type.Name} : IReadOperation<IAsyncCursor<BsonDocument>>");
                InterfaceImplNullableFlag(type, typeof(IReadOperation<>), 2).Should().Be(1, $"{type.Name} : IReadOperation<IAsyncCursor<BsonDocument>> over a BsonDocument");
            }

            foreach (var type in new[] { typeof(ListCollectionsOperation), typeof(ListIndexesUsingCommandOperation) })
            {
                InterfaceImplNullableFlag(type, typeof(IExecutableInRetryableReadContext<>), 1).Should().Be(1, $"{type.Name} : IExecutableInRetryableReadContext<IAsyncCursor<BsonDocument>>");
                InterfaceImplNullableFlag(type, typeof(IExecutableInRetryableReadContext<>), 2).Should().Be(1, $"{type.Name} : IExecutableInRetryableReadContext<IAsyncCursor<BsonDocument>> over a BsonDocument");
            }

            // the map-reduce output operation's results are non-null (its WriteCommandOperation always reads the reply)
            foreach (var @interface in new[] { typeof(IWriteOperation<>), typeof(IRetryableWriteOperation<>), typeof(IExecutableInRetryableWriteContext<>) })
            {
                InterfaceImplNullableFlag(MapReduceType("MapReduceOutputToCollectionOperation"), @interface, 1).Should().Be(1, $"MapReduceOutputToCollectionOperation : {@interface.Name}<BsonDocument>");
            }

            // E4: MapReduceOperation<TResult> reads its results as TResult[]? (raw flag 2) of a bare TResult (raw flag 1)
            var createOperation = Methods(MapReduceType("MapReduceOperation`1"), "CreateOperation").Single();
            NullableFlag(createOperation.ReturnParameter, 0).Should().Be(1, "CreateOperation returns a ReadCommandOperation");
            NullableFlag(createOperation.ReturnParameter, 1).Should().Be(2, "CreateOperation returns a ReadCommandOperation<TResult[]?>");
            NullableFlag(createOperation.ReturnParameter, 2).Should().Be(1, "CreateOperation returns a ReadCommandOperation<TResult[]?> of a bare TResult");
            // E14: the distinct reply's values are a TValue[]? of a bare TValue
            var values = Nested(typeof(DistinctOperation<>), "DistinctResult").GetField("Values");
            NullableFlag(values, 0).Should().Be(2, "DistinctResult.Values is a TValue[]?");
            NullableFlag(values, 1).Should().Be(1, "DistinctResult.Values carries a bare TValue");

            // the guarded inputs stay non-null (the three list operations' unguarded encoder settings are P3 nullable)
            AssertParameters(typeof(FindOperation<>).GetConstructors().Single());
            AssertParameters(typeof(DistinctOperation<>).GetConstructors().Single());
            AssertParameters(typeof(ListDatabasesOperation).GetConstructors().Single(), "messageEncoderSettings");
            AssertParameters(typeof(ListIndexesOperation).GetConstructors().Single(), "messageEncoderSettings");
            AssertParameters(typeof(ListIndexesUsingCommandOperation).GetConstructors().Single(), "messageEncoderSettings");
            foreach (var type in new[] { typeof(CountOperation), typeof(CountDocumentsOperation), typeof(EstimatedDocumentCountOperation), typeof(ListCollectionsOperation) })
            {
                AssertParameters(type.GetConstructors().Single());
            }

            AssertParameters(MapReduceType("MapReduceOperationBase").GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single());
            AssertParameters(MapReduceType("MapReduceOperation`1").GetConstructors().Single());
            AssertParameters(MapReduceType("MapReduceOutputToCollectionOperation").GetConstructors().Single());

            // no flow attribute anywhere in the 12 files
            foreach (var type in Task4Types())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)))
                {
                    foreach (var parameter in method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>()))
                    {
                        FlowAttributes(parameter).Should().BeEmpty($"{type.Name}.{method.Name} {parameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void Task4_guarded_read_concern_setters_reject_null()
        {
            // E1b: the six guarded ReadConcern setters stay non-null (guard wins) with their ReadConcern.Default initializer
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();
            var mapReduce = Activator.CreateInstance(
                MapReduceType("MapReduceOperation`1").MakeGenericType(typeof(BsonDocument)),
                collectionNamespace, new BsonJavaScript("map"), new BsonJavaScript("reduce"), BsonDocumentSerializer.Instance, settings);
            foreach (var operation in new object[]
            {
                new FindOperation<BsonDocument>(collectionNamespace, BsonDocumentSerializer.Instance, settings),
                new CountOperation(collectionNamespace, settings),
                new CountDocumentsOperation(collectionNamespace, settings),
                new EstimatedDocumentCountOperation(collectionNamespace, settings),
                new DistinctOperation<BsonValue>(collectionNamespace, BsonValueSerializer.Instance, "x", settings),
                mapReduce
            })
            {
                var property = operation.GetType().GetProperty("ReadConcern");
                var info = __context.Create(property);
                info.ReadState.Should().Be(NullabilityState.NotNull, $"{operation.GetType().Name}.ReadConcern");
                info.WriteState.Should().Be(NullabilityState.NotNull, $"{operation.GetType().Name}.ReadConcern setter");
                property.GetValue(operation).Should().BeSameAs(ReadConcern.Default);
                var exception = Record.Exception(() => property.SetValue(operation, null));
                exception.Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<ArgumentNullException>();
                property.SetValue(operation, ReadConcern.Majority);
                property.GetValue(operation).Should().BeSameAs(ReadConcern.Majority);
            }
        }

        [Fact]
        public void Task4_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Property(typeof(IReadOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IRetryableWriteOperation<>), "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(ICommandCreator), "CreateCommand").Single(), "connectionDescription").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(IExecutableInRetryableReadContext<>), "Execute").Single(), "context").ReadState.Should().Be(NullabilityState.NotNull);

            // every read operation reports a literal operation name: a legal narrowing of the interface's string?
            AssertInterfaceParityWithNarrowedResults(typeof(FindOperation<BsonDocument>), typeof(IReadOperation<IAsyncCursor<BsonDocument>>), "get_OperationName");
            AssertInterfaceParity(typeof(FindOperation<BsonDocument>), typeof(IExecutableInRetryableReadContext<IAsyncCursor<BsonDocument>>));
            AssertInterfaceParity(typeof(FindOperation<BsonDocument>), typeof(ICommandCreator));
            AssertInterfaceParityWithNarrowedResults(typeof(CountOperation), typeof(IReadOperation<long>), "get_OperationName");
            AssertInterfaceParity(typeof(CountOperation), typeof(IExecutableInRetryableReadContext<long>));
            AssertInterfaceParity(typeof(CountOperation), typeof(ICommandCreator));
            AssertInterfaceParityWithNarrowedResults(typeof(CountDocumentsOperation), typeof(IReadOperation<long>), "get_OperationName");
            AssertInterfaceParityWithNarrowedResults(typeof(EstimatedDocumentCountOperation), typeof(IReadOperation<long>), "get_OperationName");
            AssertInterfaceParityWithNarrowedResults(typeof(DistinctOperation<BsonValue>), typeof(IReadOperation<IAsyncCursor<BsonValue>>), "get_OperationName");
            AssertInterfaceParity(typeof(DistinctOperation<BsonValue>), typeof(ICommandCreator));
            AssertInterfaceParityWithNarrowedResults(typeof(ListCollectionsOperation), typeof(IReadOperation<IAsyncCursor<BsonDocument>>), "get_OperationName");
            AssertInterfaceParity(typeof(ListCollectionsOperation), typeof(IExecutableInRetryableReadContext<IAsyncCursor<BsonDocument>>));
            AssertInterfaceParityWithNarrowedResults(typeof(ListDatabasesOperation), typeof(IReadOperation<IAsyncCursor<BsonDocument>>), "get_OperationName");
            AssertInterfaceParityWithNarrowedResults(typeof(ListIndexesOperation), typeof(IReadOperation<IAsyncCursor<BsonDocument>>), "get_OperationName");
            AssertInterfaceParityWithNarrowedResults(typeof(ListIndexesUsingCommandOperation), typeof(IReadOperation<IAsyncCursor<BsonDocument>>), "get_OperationName");
            AssertInterfaceParity(typeof(ListIndexesUsingCommandOperation), typeof(IExecutableInRetryableReadContext<IAsyncCursor<BsonDocument>>));
            AssertInterfaceParityWithNarrowedResults(MapReduceType("MapReduceOperation`1").MakeGenericType(typeof(BsonDocument)), typeof(IReadOperation<IAsyncCursor<BsonDocument>>), "get_OperationName");
            var mapReduceOutput = MapReduceType("MapReduceOutputToCollectionOperation");
            AssertInterfaceParityWithNarrowedResults(mapReduceOutput, typeof(IWriteOperation<BsonDocument>), "get_OperationName");
            // the map-reduce output operation's write concern is nullable like the interface's (no narrowing)
            AssertInterfaceParity(mapReduceOutput, typeof(IRetryableWriteOperation<BsonDocument>));
            AssertInterfaceParity(mapReduceOutput, typeof(IExecutableInRetryableWriteContext<BsonDocument>));
            Property(mapReduceOutput, "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Task4_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(FindOperation<>)).Should().Be(2); // Execute (binding), Execute (context)
            AssertAsyncTwinParity(typeof(CountOperation)).Should().Be(2); // Execute (binding), Execute (context)
            AssertAsyncTwinParity(typeof(CountDocumentsOperation)).Should().Be(1); // Execute
            AssertAsyncTwinParity(typeof(EstimatedDocumentCountOperation)).Should().Be(1); // Execute
            AssertAsyncTwinParity(typeof(DistinctOperation<>)).Should().Be(1); // Execute
            AssertAsyncTwinParity(typeof(ListCollectionsOperation)).Should().Be(2); // Execute (binding), Execute (context)
            AssertAsyncTwinParity(typeof(ListDatabasesOperation)).Should().Be(1); // Execute
            AssertAsyncTwinParity(typeof(ListIndexesOperation)).Should().Be(1); // Execute
            AssertAsyncTwinParity(typeof(ListIndexesUsingCommandOperation)).Should().Be(2); // Execute (binding), Execute (context)
            AssertAsyncTwinParity(MapReduceType("MapReduceOperationBase")).Should().Be(0);
            AssertAsyncTwinParity(MapReduceType("MapReduceOperation`1")).Should().Be(1); // Execute
            AssertAsyncTwinParity(MapReduceType("MapReduceOutputToCollectionOperation")).Should().Be(3); // Execute (binding), Execute (context), ExecuteAttempt
            AssertAsyncTwinParity(Nested(typeof(DistinctOperation<>), "DistinctResult")).Should().Be(0);
            AssertAsyncTwinParity(Nested(typeof(DistinctOperation<>), "DistinctResultDeserializer")).Should().Be(0);
        }

        [Fact]
        public void Read_operations_start_without_their_optional_members_and_omit_them_from_their_commands()
        {
            // E1a: every optional member starts null and the command adds it only when it is set (the E13 factories run only
            // when their condition holds); with a default read concern and a plain session no readConcern is sent either
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();

            var find = new FindOperation<BsonDocument>(collectionNamespace, BsonDocumentSerializer.Instance, settings);
            new object[] { find.Collation, find.Comment, find.Filter, find.Hint, find.Let, find.Max, find.Min, find.Projection, find.Sort }.Should().OnlyContain(x => x == null);
            find.CreateCommand(operationContext, connectionDescription).Should().Be(new BsonDocument("find", "c"));
            find.Skip = 1;
            find.Limit = -2;
            find.MaxTime = TimeSpan.FromSeconds(1);
            find.Collation = new Collation("en");
            find.CreateCommand(operationContext, connectionDescription).Should().Be(new BsonDocument
            {
                { "find", "c" }, { "skip", 1 }, { "limit", 2 }, { "singleBatch", true }, { "maxTimeMS", 1000 }, { "collation", new BsonDocument("locale", "en") }
            });

            var count = new CountOperation(collectionNamespace, settings);
            new object[] { count.Collation, count.Comment, count.Filter, count.Hint }.Should().OnlyContain(x => x == null);
            count.CreateCommand(operationContext, connectionDescription).Should().Be(new BsonDocument("count", "c"));
            count.Limit = 3;
            count.Skip = 4;
            count.CreateCommand(operationContext, connectionDescription).Should().Be(new BsonDocument { { "count", "c" }, { "limit", 3L }, { "skip", 4L } });

            var countDocuments = new CountDocumentsOperation(collectionNamespace, settings);
            new object[] { countDocuments.Collation, countDocuments.Comment, countDocuments.Filter, countDocuments.Hint }.Should().OnlyContain(x => x == null);
            new EstimatedDocumentCountOperation(collectionNamespace, settings).Comment.Should().BeNull();

            var distinct = new DistinctOperation<BsonValue>(collectionNamespace, BsonValueSerializer.Instance, "x", settings);
            new object[] { distinct.Collation, distinct.Comment, distinct.Filter }.Should().OnlyContain(x => x == null);
            distinct.CreateCommand(operationContext, connectionDescription).Should().Be(new BsonDocument { { "distinct", "c" }, { "key", "x" } });

            // P3: the three list operations that do not guard their encoder settings accept null
            var listDatabases = new ListDatabasesOperation(messageEncoderSettings: null);
            new object[] { listDatabases.Comment, listDatabases.Filter, listDatabases.MessageEncoderSettings }.Should().OnlyContain(x => x == null);
            listDatabases.CreateCommand().Should().Be(new BsonDocument("listDatabases", 1));
            var listIndexes = new ListIndexesOperation(collectionNamespace, messageEncoderSettings: null);
            new object[] { listIndexes.Comment, listIndexes.MessageEncoderSettings }.Should().OnlyContain(x => x == null);
            var listIndexesUsingCommand = new ListIndexesUsingCommandOperation(collectionNamespace, messageEncoderSettings: null);
            new object[] { listIndexesUsingCommand.Comment, listIndexesUsingCommand.MessageEncoderSettings }.Should().OnlyContain(x => x == null);
            var listCollections = new ListCollectionsOperation(collectionNamespace.DatabaseNamespace, settings);
            new object[] { listCollections.Comment, listCollections.Filter }.Should().OnlyContain(x => x == null);
        }

        [Fact]
        public void Map_reduce_operations_start_without_their_optional_members_and_omit_them_from_their_commands()
        {
            // E1a: the map-reduce scope, finalize function, filter, sort and collation start null and are omitted; the output
            // operation's write concern starts null and a null write concern sends none (the server default)
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var output = Activator.CreateInstance(
                MapReduceType("MapReduceOutputToCollectionOperation"),
                new CollectionNamespace("d", "c"), new CollectionNamespace("d", "out"), new BsonJavaScript("map"), new BsonJavaScript("reduce"), new MessageEncoderSettings());
            foreach (var name in new[] { "Collation", "Filter", "FinalizeFunction", "Scope", "Sort", "WriteConcern" })
            {
                output.GetType().GetProperty(name).GetValue(output).Should().BeNull(name);
            }

            var createCommand = output.GetType().GetMethod("CreateCommand", BindingFlags.NonPublic | BindingFlags.Instance);
            createCommand.Invoke(output, new object[] { operationContext, connectionDescription, null }).Should().Be(new BsonDocument
            {
                { "mapReduce", "c" }, { "map", new BsonJavaScript("map") }, { "reduce", new BsonJavaScript("reduce") }, { "out", new BsonDocument { { "replace", "out" }, { "db", "d" } } }
            });
        }

        [Fact]
        public void DistinctResultDeserializer_leaves_absent_members_null()
        {
            // E14, and the exception half of the hybrid values!: a reply without values (or atClusterTime) leaves them null
            var deserializerType = Nested(typeof(DistinctOperation<>), "DistinctResultDeserializer").MakeGenericType(typeof(int));
            var deserializer = (IBsonSerializer)Activator.CreateInstance(deserializerType, Int32Serializer.Instance);
            object Deserialize(BsonDocument document)
            {
                using var reader = new BsonDocumentReader(document);
                return deserializer.Deserialize(BsonDeserializationContext.CreateRoot(reader), new BsonDeserializationArgs { NominalType = deserializer.ValueType });
            }

            var resultType = deserializer.ValueType;
            var empty = Deserialize(new BsonDocument("ok", 1));
            resultType.GetField("AtClusterTime").GetValue(empty).Should().BeNull();
            resultType.GetField("Values").GetValue(empty).Should().BeNull();
            resultType.GetField("Values").GetValue(Deserialize(new BsonDocument("values", BsonNull.Value))).Should().BeNull();

            var full = Deserialize(new BsonDocument { { "values", new BsonArray { 1, 2 } }, { "atClusterTime", new BsonTimestamp(3, 4) }, { "ok", 1 } });
            resultType.GetField("AtClusterTime").GetValue(full).Should().Be(new BsonTimestamp(3, 4));
            ((int[])resultType.GetField("Values").GetValue(full)).Should().Equal(1, 2);

            deserializer.Equals(null).Should().BeFalse();
            deserializer.Equals(Activator.CreateInstance(deserializerType, Int32Serializer.Instance)).Should().BeTrue();
        }

        // ---- Task 5: aggregation and change streams ----

        // every type declared in the 4 Task 5 files (AggregateOperation.cs also declares the nested AggregateResult and its two
        // deserializers, AggregateToCollectionOperation.cs the nested MayUseSecondary, ChangeStreamOperation.cs the
        // IChangeStreamOperation interface, ChangeStreamCursor.cs the nested ResumeValues; compiler-generated closures and async
        // state machines are skipped)
        private static Type[] Task5Types() => new[]
        {
            typeof(AggregateOperation<>), typeof(AggregateOperation<>.AggregateResult), typeof(AggregateOperation<>.AggregateResultDeserializer),
            typeof(AggregateOperation<>.CursorDeserializer), typeof(AggregateToCollectionOperation), typeof(AggregateToCollectionOperation.MayUseSecondary),
            typeof(IChangeStreamOperation<>), typeof(ChangeStreamOperation<>), typeof(ChangeStreamCursor<>), typeof(ChangeStreamCursor<>.ResumeValues)
        };

        // the nullable reference positions: E1a, the optional settable members and their backing fields (unguarded setters,
        // left null by every constructor; the commands and the $changeStream stage add them only when they are not null), the
        // collection or database namespace each constructor leaves unset (the change stream's cluster constructor leaves both),
        // and AggregateToCollectionOperation's read concern, read preference and write concern (unguarded, no initializer); E5,
        // the read preference of the may-use-secondary criteria (null when no read preference applies; WritableServerSelector
        // then falls back to the primary) and the effective read preference CreateOperation receives; E14, the aggregate
        // reply's absent members (atClusterTime only for snapshot reads, ns/postBatchResumeToken only in a cursor reply,
        // firstBatch/result an ArraySerializer result) and the deserializers' Equals(object?); E19, the change stream's resume
        // values (from the nullable ChangeStreamOptions, reset by the cursor from ResumeValues), the cursor's current batch
        // (null before the first MoveNext and after MoveNext returned false), resume tokens and initial values, and the two
        // initial-value helpers (null unless the first batch was empty or no start point was given)
        private static string[] Task5Nullable() => new[]
        {
            "AggregateOperation`1._collation", "AggregateOperation`1._collectionNamespace", "AggregateOperation`1._comment",
            "AggregateOperation`1._databaseNamespace", "AggregateOperation`1._hint", "AggregateOperation`1._let",
            "AggregateOperation`1.Collation", "AggregateOperation`1.CollectionNamespace", "AggregateOperation`1.Comment",
            "AggregateOperation`1.DatabaseNamespace", "AggregateOperation`1.Hint", "AggregateOperation`1.Let",
            "AggregateResult.AtClusterTime", "AggregateResult.CollectionNamespace", "AggregateResult.PostBatchResumeToken", "AggregateResult.Results",
            "AggregateResultDeserializer.Equals(obj)", "CursorDeserializer.Equals(obj)",
            "AggregateToCollectionOperation._collation", "AggregateToCollectionOperation._collectionNamespace", "AggregateToCollectionOperation._comment",
            "AggregateToCollectionOperation._hint", "AggregateToCollectionOperation._let", "AggregateToCollectionOperation._readConcern",
            "AggregateToCollectionOperation._readPreference", "AggregateToCollectionOperation._writeConcern",
            "AggregateToCollectionOperation.Collation", "AggregateToCollectionOperation.CollectionNamespace", "AggregateToCollectionOperation.Comment",
            "AggregateToCollectionOperation.Hint", "AggregateToCollectionOperation.Let", "AggregateToCollectionOperation.ReadConcern",
            "AggregateToCollectionOperation.ReadPreference", "AggregateToCollectionOperation.WriteConcern",
            "AggregateToCollectionOperation.CreateOperation(effectiveReadPreference)",
            "MayUseSecondary..ctor(readPreference)", "MayUseSecondary.EffectiveReadPreference", "MayUseSecondary.ReadPreference",
            "IChangeStreamOperation`1.ResumeAfter", "IChangeStreamOperation`1.StartAfter", "IChangeStreamOperation`1.StartAtOperationTime",
            "ChangeStreamOperation`1._collation", "ChangeStreamOperation`1._collectionNamespace", "ChangeStreamOperation`1._comment",
            "ChangeStreamOperation`1._databaseNamespace", "ChangeStreamOperation`1._resumeAfter", "ChangeStreamOperation`1._startAfter",
            "ChangeStreamOperation`1._startAtOperationTime",
            "ChangeStreamOperation`1.Collation", "ChangeStreamOperation`1.CollectionNamespace", "ChangeStreamOperation`1.Comment",
            "ChangeStreamOperation`1.DatabaseNamespace", "ChangeStreamOperation`1.ResumeAfter", "ChangeStreamOperation`1.StartAfter",
            "ChangeStreamOperation`1.StartAtOperationTime",
            "ChangeStreamOperation`1.GetInitialPostBatchResumeTokenIfRequired()", "ChangeStreamOperation`1.GetInitialOperationTimeIfRequired()",
            "ChangeStreamCursor`1._current", "ChangeStreamCursor`1._documentResumeToken", "ChangeStreamCursor`1._initialOperationTime",
            "ChangeStreamCursor`1._postBatchResumeToken", "ChangeStreamCursor`1._initialResumeAfter", "ChangeStreamCursor`1._initialStartAfter",
            "ChangeStreamCursor`1._initialStartAtOperationTime",
            "ChangeStreamCursor`1..ctor(aggregatePostBatchResumeToken)", "ChangeStreamCursor`1..ctor(initialOperationTime)",
            "ChangeStreamCursor`1..ctor(initialStartAfter)", "ChangeStreamCursor`1..ctor(initialResumeAfter)",
            "ChangeStreamCursor`1..ctor(initialStartAtOperationTime)", "ChangeStreamCursor`1.GetResumeToken()",
            "ResumeValues.ResumeAfter", "ResumeValues.StartAfter", "ResumeValues.StartAtOperationTime"
        };

        [Fact]
        public void Task5_reflection_sweep()
        {
            var nullable = Task5Nullable();
            nullable.Should().HaveCount(73).And.OnlyHaveUniqueItems(); // aggregate 18, aggregate to collection 20, change stream 19, cursor 16

            var failures = new List<string>();
            var visited = SweepAll(Task5Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(240); // every reference position of the 10 types (independent of the annotations), counted by hand:
            // AggregateOperation 60 (10 fields, 11 properties, 11 constructor parameters, 28 method positions; the operation-id
            // disposer is a struct), AggregateResult 4, AggregateResultDeserializer 5, CursorDeserializer 5,
            // AggregateToCollectionOperation 56, MayUseSecondary 4, IChangeStreamOperation 9, ChangeStreamOperation 64,
            // ChangeStreamCursor 30 (12 fields, Current, 10 constructor parameters, 7 method positions; ResumeValues and
            // ValueTask are structs), ResumeValues 3
        }

        [Fact]
        public void Task5_pins()
        {
            // the aggregate operation carries its caller's TResult: IAsyncCursor<T> (non-null) over a bare T
            InterfaceImplNullableFlag(typeof(AggregateOperation<>), typeof(IReadOperation<>), 1).Should().Be(1, "AggregateOperation : IReadOperation<IAsyncCursor<T>>");
            InterfaceImplNullableFlag(typeof(AggregateOperation<>), typeof(IReadOperation<>), 2).Should().Be(1, "AggregateOperation : IReadOperation<IAsyncCursor<T>> over a bare T");
            InterfaceImplNullableFlag(typeof(AggregateOperation<>), typeof(IExecutableInRetryableReadContext<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(AggregateOperation<>), typeof(IExecutableInRetryableReadContext<>), 2).Should().Be(1);
            // the change stream operation reads a non-null IChangeStreamCursor<T> of a bare T; the cursor carries a bare T
            InterfaceImplNullableFlag(typeof(IChangeStreamOperation<>), typeof(IReadOperation<>), 1).Should().Be(1, "IChangeStreamOperation : IReadOperation<IChangeStreamCursor<T>>");
            InterfaceImplNullableFlag(typeof(IChangeStreamOperation<>), typeof(IReadOperation<>), 2).Should().Be(1, "IChangeStreamOperation : IReadOperation<IChangeStreamCursor<T>> over a bare T");
            InterfaceImplNullableFlag(typeof(ChangeStreamOperation<>), typeof(IChangeStreamOperation<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(ChangeStreamCursor<>), typeof(IChangeStreamCursor<>), 1).Should().Be(1);
            // the aggregate-to-collection results are non-null (its WriteCommandOperation always reads the reply)
            foreach (var @interface in new[] { typeof(IWriteOperation<>), typeof(IRetryableWriteOperation<>), typeof(IExecutableInRetryableWriteContext<>) })
            {
                InterfaceImplNullableFlag(typeof(AggregateToCollectionOperation), @interface, 1).Should().Be(1, $"AggregateToCollectionOperation : {@interface.Name}<BsonDocument>");
            }

            // E19: ChangeStreamCursor<T>.Current is a non-null IEnumerable<TDocument> (the 1e interface shape, with a pass-through !)
            var current = typeof(ChangeStreamCursor<>).GetProperty("Current");
            NullableFlag(current, 0).Should().Be(1, "ChangeStreamCursor.Current is IEnumerable<TDocument>");
            NullableFlag(current, 1).Should().Be(1, "ChangeStreamCursor.Current carries a bare TDocument");
            // E14: the aggregate reply's results are a TResult[]? of a bare TResult, and the deserializers return a non-null result
            var results = typeof(AggregateOperation<>.AggregateResult).GetField("Results");
            NullableFlag(results, 0).Should().Be(2, "AggregateResult.Results is a TResult[]?");
            NullableFlag(results, 1).Should().Be(1, "AggregateResult.Results carries a bare TResult");
            Return(Methods(typeof(AggregateOperation<>.AggregateResultDeserializer), "Deserialize").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(AggregateOperation<>.CursorDeserializer), "Deserialize").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // the guarded inputs stay non-null (only the change stream cursor's resume values and initial values are optional)
            foreach (var constructor in typeof(AggregateOperation<>).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Concat(typeof(AggregateToCollectionOperation).GetConstructors())
                .Concat(typeof(ChangeStreamOperation<>).GetConstructors())
                .Concat(typeof(AggregateOperation<>.AggregateResultDeserializer).GetConstructors())
                .Concat(typeof(AggregateOperation<>.CursorDeserializer).GetConstructors()))
            {
                AssertParameters(constructor);
            }

            AssertParameters(typeof(ChangeStreamCursor<>).GetConstructors().Single(), "aggregatePostBatchResumeToken", "initialOperationTime", "initialStartAfter", "initialResumeAfter", "initialStartAtOperationTime");
            AssertParameters(typeof(AggregateToCollectionOperation.MayUseSecondary).GetConstructors().Single(), "readPreference");

            // no flow attribute anywhere in the 4 files
            foreach (var type in Task5Types())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)))
                {
                    foreach (var parameter in method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>()))
                    {
                        FlowAttributes(parameter).Should().BeEmpty($"{type.Name}.{method.Name} {parameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void Task5_guarded_read_concern_setters_reject_null()
        {
            // E1b: the aggregate and change stream read concerns stay non-null (guard wins) with their ReadConcern.Default initializer
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();
            foreach (var operation in new object[]
            {
                new AggregateOperation<BsonDocument>(collectionNamespace, Array.Empty<BsonDocument>(), BsonDocumentSerializer.Instance, settings),
                new ChangeStreamOperation<BsonDocument>(collectionNamespace, Array.Empty<BsonDocument>(), BsonDocumentSerializer.Instance, settings)
            })
            {
                var property = operation.GetType().GetProperty("ReadConcern");
                var info = __context.Create(property);
                info.ReadState.Should().Be(NullabilityState.NotNull, $"{operation.GetType().Name}.ReadConcern");
                info.WriteState.Should().Be(NullabilityState.NotNull, $"{operation.GetType().Name}.ReadConcern setter");
                property.GetValue(operation).Should().BeSameAs(ReadConcern.Default);
                var exception = Record.Exception(() => property.SetValue(operation, null));
                exception.Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<ArgumentNullException>();
                property.SetValue(operation, ReadConcern.Majority);
                property.GetValue(operation).Should().BeSameAs(ReadConcern.Majority);
            }

            // AggregateToCollectionOperation's concerns are unguarded and accept null
            var toCollection = new AggregateToCollectionOperation(collectionNamespace, new[] { new BsonDocument("$out", "out") }, settings) { ReadConcern = ReadConcern.Majority };
            toCollection.ReadConcern = null;
            toCollection.ReadConcern.Should().BeNull();
        }

        [Fact]
        public void Task5_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal); E5: the may-use-secondary
            // criteria's read preferences are nullable
            Property(typeof(IReadOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IRetryableWriteOperation<>), "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(IChangeStreamCursor<>), "GetResumeToken").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IMayUseSecondaryCriteria), "ReadPreference").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IMayUseSecondaryCriteria), "EffectiveReadPreference").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IMayUseSecondaryCriteria), "EffectiveReadPreference").WriteState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IChangeStreamOperation<>), "ResumeAfter").ReadState.Should().Be(NullabilityState.Nullable);

            // every operation reports a literal operation name: a legal narrowing of the interface's string?
            AssertInterfaceParityWithNarrowedResults(typeof(AggregateOperation<BsonDocument>), typeof(IReadOperation<IAsyncCursor<BsonDocument>>), "get_OperationName");
            AssertInterfaceParity(typeof(AggregateOperation<BsonDocument>), typeof(IExecutableInRetryableReadContext<IAsyncCursor<BsonDocument>>));
            AssertInterfaceParity(typeof(AggregateOperation<BsonDocument>), typeof(ICommandCreator));
            AssertInterfaceParityWithNarrowedResults(typeof(AggregateToCollectionOperation), typeof(IWriteOperation<BsonDocument>), "get_OperationName");
            // its write concern is nullable like the interface's (no narrowing)
            AssertInterfaceParity(typeof(AggregateToCollectionOperation), typeof(IRetryableWriteOperation<BsonDocument>));
            AssertInterfaceParity(typeof(AggregateToCollectionOperation), typeof(IExecutableInRetryableWriteContext<BsonDocument>));
            AssertInterfaceParity(typeof(AggregateToCollectionOperation.MayUseSecondary), typeof(IMayUseSecondaryCriteria));
            AssertInterfaceParity(typeof(ChangeStreamOperation<BsonDocument>), typeof(IChangeStreamOperation<BsonDocument>));
            AssertInterfaceParityWithNarrowedResults(typeof(ChangeStreamOperation<BsonDocument>), typeof(IReadOperation<IChangeStreamCursor<BsonDocument>>), "get_OperationName");
            AssertInterfaceParity(typeof(ChangeStreamCursor<BsonDocument>), typeof(IChangeStreamCursor<BsonDocument>));
            AssertInterfaceParity(typeof(ChangeStreamCursor<BsonDocument>), typeof(IAsyncCursor<BsonDocument>));
            // IAsyncCursor<T>.Current is declared with the interface's type parameter, which the parity helper skips: compare it here
            Property(typeof(ChangeStreamCursor<>), "Current").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task5_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(AggregateOperation<>)).Should().Be(2); // Execute (binding), Execute (context)
            AssertAsyncTwinParity(typeof(AggregateToCollectionOperation)).Should().Be(3); // Execute (binding), Execute (context), ExecuteAttempt
            AssertAsyncTwinParity(typeof(IChangeStreamOperation<>)).Should().Be(1); // Resume
            AssertAsyncTwinParity(typeof(ChangeStreamOperation<>)).Should().Be(3); // Execute, Resume, ExecuteAggregateOperation
            // Dispose (MoveNext and Resume take only a CancellationToken on both twins)
            AssertAsyncTwinParity(typeof(ChangeStreamCursor<>)).Should().Be(1);
            foreach (var type in new[]
            {
                typeof(AggregateOperation<>.AggregateResult), typeof(AggregateOperation<>.AggregateResultDeserializer), typeof(AggregateOperation<>.CursorDeserializer),
                typeof(AggregateToCollectionOperation.MayUseSecondary), typeof(ChangeStreamCursor<>.ResumeValues)
            })
            {
                AssertAsyncTwinParity(type).Should().Be(0, type.Name);
            }
        }

        [Fact]
        public void AggregateOperation_starts_without_its_optional_members_and_omits_them_from_its_command()
        {
            // E1a: every optional member starts null and the command adds it only when it is set (the E13 factories run only
            // when their condition holds); with a default read concern and a plain session no readConcern is sent either
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var settings = new MessageEncoderSettings();
            var pipeline = new[] { new BsonDocument("$match", new BsonDocument("x", 1)) };

            var aggregate = new AggregateOperation<BsonDocument>(new CollectionNamespace("d", "c"), pipeline, BsonDocumentSerializer.Instance, settings);
            new object[] { aggregate.Collation, aggregate.Comment, aggregate.Hint, aggregate.Let, aggregate.DatabaseNamespace }.Should().OnlyContain(x => x == null);
            aggregate.CreateCommand(operationContext, connectionDescription).Should().Be(new BsonDocument
            {
                { "aggregate", "c" }, { "pipeline", new BsonArray(pipeline) }, { "cursor", new BsonDocument() }
            });
            aggregate.AllowDiskUse = true;
            aggregate.BatchSize = 2;
            aggregate.MaxTime = TimeSpan.FromSeconds(1);
            aggregate.Collation = new Collation("en");
            aggregate.Hint = "x_1";
            aggregate.Let = new BsonDocument("v", 1);
            aggregate.Comment = "note";
            aggregate.CreateCommand(operationContext, connectionDescription).Should().Be(new BsonDocument
            {
                { "aggregate", "c" }, { "pipeline", new BsonArray(pipeline) }, { "allowDiskUse", true }, { "maxTimeMS", 1000 },
                { "collation", new BsonDocument("locale", "en") }, { "hint", "x_1" }, { "let", new BsonDocument("v", 1) }, { "comment", "note" },
                { "cursor", new BsonDocument("batchSize", 2) }
            });

            // the database constructor leaves the collection namespace null and aggregates over the database
            var databaseAggregate = new AggregateOperation<BsonDocument>(new DatabaseNamespace("d"), pipeline, BsonDocumentSerializer.Instance, settings);
            databaseAggregate.CollectionNamespace.Should().BeNull();
            databaseAggregate.CreateCommand(operationContext, connectionDescription)["aggregate"].Should().Be(new BsonInt32(1));
        }

        [Fact]
        public void AggregateResultDeserializer_leaves_absent_members_null()
        {
            // E14, and the exception half of the hybrid result!: a reply with neither a cursor nor a result deserializes to null
            var deserializer = new AggregateOperation<BsonDocument>.AggregateResultDeserializer(BsonDocumentSerializer.Instance);
            AggregateOperation<BsonDocument>.AggregateResult Deserialize(BsonDocument document)
            {
                using var reader = new BsonDocumentReader(document);
                return deserializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
            }

            Deserialize(new BsonDocument("ok", 1)).Should().BeNull();

            var cursorResult = Deserialize(BsonDocument.Parse("{ cursor : { id : NumberLong(0), ns : 'd.c', firstBatch : [ { a : 1 } ] }, ok : 1 }"));
            cursorResult.AtClusterTime.Should().BeNull();
            cursorResult.PostBatchResumeToken.Should().BeNull();
            cursorResult.CursorId.Should().Be(0);
            cursorResult.CollectionNamespace.Should().Be(new CollectionNamespace("d", "c"));
            cursorResult.Results.Should().Equal(new BsonDocument("a", 1));

            var legacyResult = Deserialize(BsonDocument.Parse("{ result : [ { a : 1 } ], ok : 1 }"));
            legacyResult.CursorId.Should().NotHaveValue();
            legacyResult.CollectionNamespace.Should().BeNull();
            legacyResult.Results.Should().Equal(new BsonDocument("a", 1));
            Deserialize(BsonDocument.Parse("{ result : null, ok : 1 }")).Results.Should().BeNull();

            deserializer.Equals(null).Should().BeFalse();
            new AggregateOperation<BsonDocument>.CursorDeserializer(BsonDocumentSerializer.Instance).Equals(null).Should().BeFalse();
        }

        [Fact]
        public void AggregateToCollectionOperation_starts_without_its_optional_members_and_omits_them_from_its_command()
        {
            // E1a/E5: the read preference, read and write concerns and the other optional members start null; the command then
            // sends no readConcern and no writeConcern (the server default); the same-database $out stage is simplified
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var outStage = new BsonDocument("$out", new BsonDocument { { "db", "d" }, { "coll", "out" } });

            var operation = new AggregateToCollectionOperation(new CollectionNamespace("d", "c"), new[] { outStage }, new MessageEncoderSettings());
            new object[] { operation.ReadPreference, operation.ReadConcern, operation.WriteConcern, operation.Collation, operation.Comment, operation.Hint, operation.Let }
                .Should().OnlyContain(x => x == null);
            operation.CreateCommand(operationContext, connectionDescription, transactionNumber: null).Should().Be(new BsonDocument
            {
                { "aggregate", "c" }, { "pipeline", new BsonArray { new BsonDocument("$out", "out") } }, { "cursor", new BsonDocument() }
            });

            // the database constructor leaves the collection namespace null
            var databaseOperation = new AggregateToCollectionOperation(new DatabaseNamespace("d"), new[] { outStage }, new MessageEncoderSettings());
            databaseOperation.CollectionNamespace.Should().BeNull();
            databaseOperation.CreateCommand(operationContext, connectionDescription, transactionNumber: null)["aggregate"].Should().Be(new BsonInt32(1));
        }

        [Fact]
        public void MayUseSecondary_without_a_read_preference_makes_WritableServerSelector_fall_back_to_the_primary()
        {
            // E5: the criteria created for an operation without a read preference have none, WritableServerSelector then
            // selects only writable servers and sets the effective read preference to the primary; with a read preference it
            // selects through it; on a direct connection the selector leaves the effective read preference null
            var clusterId = new ClusterId();
            var primary = ServerDescriptionHelper.Connected(clusterId, new DnsEndPoint("localhost", 27017), ServerType.ReplicaSetPrimary);
            var secondary = ServerDescriptionHelper.Connected(clusterId, new DnsEndPoint("localhost", 27018), ServerType.ReplicaSetSecondary);
            var cluster = new ClusterDescription(clusterId, false, null, ClusterType.ReplicaSet, new[] { primary, secondary });

            var noReadPreference = new AggregateToCollectionOperation.MayUseSecondary(null);
            noReadPreference.ReadPreference.Should().BeNull();
            noReadPreference.EffectiveReadPreference.Should().BeNull();
            new WritableServerSelector(noReadPreference).SelectServers(cluster, cluster.Servers).Should().Equal(primary);
            noReadPreference.EffectiveReadPreference.Should().Be(ReadPreference.Primary);

            var secondaryReadPreference = new AggregateToCollectionOperation.MayUseSecondary(ReadPreference.Secondary);
            new WritableServerSelector(secondaryReadPreference).SelectServers(cluster, cluster.Servers).Should().Equal(secondary);
            secondaryReadPreference.EffectiveReadPreference.Should().Be(ReadPreference.Secondary);

            var direct = new ClusterDescription(clusterId, true, null, ClusterType.ReplicaSet, new[] { secondary });
            var directCriteria = new AggregateToCollectionOperation.MayUseSecondary(null);
            new WritableServerSelector(directCriteria).SelectServers(direct, direct.Servers).Should().Equal(secondary);
            directCriteria.EffectiveReadPreference.Should().BeNull();
        }

        [Fact]
        public void ChangeStreamOperation_starts_without_resume_values_and_omits_them_from_its_change_stream_stage()
        {
            // E19: the resume values, collation and comment start null and the $changeStream stage adds them only when set; the
            // collection constructor leaves the database namespace null, the cluster constructor both (it watches the cluster
            // through the admin database)
            var collectionNamespace = new CollectionNamespace("d", "c");
            var operation = new ChangeStreamOperation<BsonDocument>(collectionNamespace, Array.Empty<BsonDocument>(), BsonDocumentSerializer.Instance, new MessageEncoderSettings());
            new object[] { operation.Collation, operation.Comment, operation.ResumeAfter, operation.StartAfter, operation.StartAtOperationTime, operation.DatabaseNamespace }
                .Should().OnlyContain(x => x == null);
            var createAggregateOperation = typeof(ChangeStreamOperation<BsonDocument>).GetMethod("CreateAggregateOperation", BindingFlags.NonPublic | BindingFlags.Instance);
            var aggregate = (AggregateOperation<RawBsonDocument>)createAggregateOperation.Invoke(operation, null);
            aggregate.Pipeline.Should().Equal(new BsonDocument("$changeStream", new BsonDocument()));
            aggregate.Collation.Should().BeNull();
            aggregate.Comment.Should().BeNull();
            aggregate.CollectionNamespace.Should().Be(collectionNamespace);

            operation.StartAfter = new BsonDocument("a", 1);
            operation.StartAtOperationTime = new BsonTimestamp(1, 2);
            operation.ResumeAfter = new BsonDocument("b", 2);
            aggregate = (AggregateOperation<RawBsonDocument>)createAggregateOperation.Invoke(operation, null);
            aggregate.Pipeline.Should().Equal(new BsonDocument("$changeStream", new BsonDocument
            {
                { "startAfter", new BsonDocument("a", 1) }, { "startAtOperationTime", new BsonTimestamp(1, 2) }, { "resumeAfter", new BsonDocument("b", 2) }
            }));

            var clusterOperation = new ChangeStreamOperation<BsonDocument>(Array.Empty<BsonDocument>(), BsonDocumentSerializer.Instance, new MessageEncoderSettings());
            clusterOperation.CollectionNamespace.Should().BeNull();
            clusterOperation.DatabaseNamespace.Should().BeNull();
            var clusterAggregate = (AggregateOperation<RawBsonDocument>)createAggregateOperation.Invoke(clusterOperation, null);
            clusterAggregate.Pipeline.Should().Equal(new BsonDocument("$changeStream", new BsonDocument("allChangesForCluster", true)));
            clusterAggregate.DatabaseNamespace.Should().Be(DatabaseNamespace.Admin);

            // the initial post-batch resume token is returned only when the first batch was empty
            var getInitialPostBatchResumeToken = typeof(ChangeStreamOperation<BsonDocument>).GetMethod("GetInitialPostBatchResumeTokenIfRequired", BindingFlags.NonPublic | BindingFlags.Instance);
            var token = new BsonDocument("_data", "t");
            var batchInfo = new Mock<ICursorBatchInfo>();
            batchInfo.SetupGet(b => b.PostBatchResumeToken).Returns(token);
            batchInfo.SetupGet(b => b.WasFirstBatchEmpty).Returns(false);
            getInitialPostBatchResumeToken.Invoke(operation, new object[] { batchInfo.Object }).Should().BeNull();
            batchInfo.SetupGet(b => b.WasFirstBatchEmpty).Returns(true);
            getInitialPostBatchResumeToken.Invoke(operation, new object[] { batchInfo.Object }).Should().BeSameAs(token);
        }

        [Fact]
        public void ChangeStreamCursor_reports_no_current_batch_and_no_resume_token_until_it_has_seen_a_document()
        {
            // E19: Current is null before the first MoveNext and after MoveNext returned false (the pass-through !); without a
            // start point or a document the resume token and every resume value are null
            var rawDocument = new RawBsonDocument(new BsonDocument { { "_id", new BsonDocument("t", 1) }, { "x", 1 } }.ToBson());
            var cursor = new Mock<IAsyncCursor<RawBsonDocument>>();
            cursor.As<ICursorBatchInfo>().SetupGet(c => c.PostBatchResumeToken).Returns((BsonDocument)null);
            cursor.SetupSequence(c => c.MoveNext(It.IsAny<CancellationToken>())).Returns(true).Returns(false);
            cursor.SetupGet(c => c.Current).Returns(new[] { rawDocument });
            var binding = new Mock<IReadBinding>();
            var session = new Mock<ICoreSessionHandle>();
            var subject = new ChangeStreamCursor<BsonDocument>(
                cursor.Object,
                BsonDocumentSerializer.Instance,
                binding.Object,
                session.Object,
                Mock.Of<IChangeStreamOperation<BsonDocument>>(),
                aggregatePostBatchResumeToken: null,
                initialOperationTime: null,
                initialStartAfter: null,
                initialResumeAfter: null,
                initialStartAtOperationTime: null,
                maxWireVersion: WireVersion.Server70);
            try
            {
                subject.Current.Should().BeNull();
                subject.GetResumeToken().Should().BeNull();
                var resumeValues = (ChangeStreamCursor<BsonDocument>.ResumeValues)typeof(ChangeStreamCursor<BsonDocument>)
                    .GetMethod("GetResumeValues", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(subject, null);
                new object[] { resumeValues.ResumeAfter, resumeValues.StartAfter, resumeValues.StartAtOperationTime }.Should().OnlyContain(x => x == null);

                subject.MoveNext().Should().BeTrue();
                subject.Current.Should().Equal(new BsonDocument { { "_id", new BsonDocument("t", 1) }, { "x", 1 } });
                subject.GetResumeToken().Should().Be(new BsonDocument("t", 1));
                subject.MoveNext().Should().BeFalse();
                subject.Current.Should().BeNull();
                subject.GetResumeToken().Should().Be(new BsonDocument("t", 1));
            }
            finally
            {
                subject.Dispose();
                rawDocument.Dispose();
            }

            cursor.Verify(c => c.Dispose(), Times.Once);
            binding.Verify(b => b.Dispose(), Times.Once);
            session.Verify(s => s.Dispose(), Times.Once);
        }

        // ---- Task 6: write requests, retryable insert/update/delete commands and find-and-modify ----

        // every type declared in the 12 Task 6 files (RetryableDeleteCommandOperation.cs and RetryableUpdateCommandOperation.cs
        // also declare their private nested request serializers; compiler-generated closures and async state machines are skipped)
        private static Type[] Task6Types() => new[]
        {
            typeof(WriteRequest), typeof(InsertRequest), typeof(DeleteRequest), typeof(UpdateRequest),
            typeof(RetryableInsertCommandOperation<>), typeof(RetryableDeleteCommandOperation), Nested(typeof(RetryableDeleteCommandOperation), "DeleteRequestSerializer"),
            typeof(RetryableUpdateCommandOperation), Nested(typeof(RetryableUpdateCommandOperation), "UpdateRequestSerializer"),
            typeof(FindAndModifyOperationBase<>), typeof(FindAndModifyValueDeserializer<>),
            typeof(FindOneAndDeleteOperation<>), typeof(FindOneAndReplaceOperation<>), typeof(FindOneAndUpdateOperation<>)
        };

        // the nullable reference positions: E11, the optional init members of the delete and update requests (every creator
        // uses the guarded constructor for the filter, update and document; the request serializers write the optional members
        // only when they are not null); E2, the insert/update/delete commands' null operation name; E1a, the optional settable
        // members and their backing fields (unguarded setters, left null by every constructor; the commands add them only when
        // they are not null), the find-and-modify write concern included (no initializer; null means the server default, like
        // IRetryableWriteOperation.WriteConcern); E4/E16, the value deserializer's Equals(object?). The find-and-modify results
        // (TResult?) are bare type-parameter positions, which the sweep skips: they are pinned through raw flags in Task6_pins
        private static string[] Task6Nullable() => new[]
        {
            "DeleteRequest.Collation", "DeleteRequest.Hint",
            "UpdateRequest.ArrayFilters", "UpdateRequest.Collation", "UpdateRequest.Hint", "UpdateRequest.Sort",
            "RetryableInsertCommandOperation`1.OperationName",
            "RetryableDeleteCommandOperation._let", "RetryableDeleteCommandOperation.Let", "RetryableDeleteCommandOperation.OperationName",
            "RetryableUpdateCommandOperation._let", "RetryableUpdateCommandOperation.Let", "RetryableUpdateCommandOperation.OperationName",
            "FindAndModifyOperationBase`1._collation", "FindAndModifyOperationBase`1._comment", "FindAndModifyOperationBase`1._writeConcern",
            "FindAndModifyOperationBase`1.Collation", "FindAndModifyOperationBase`1.Comment", "FindAndModifyOperationBase`1.WriteConcern",
            "FindAndModifyValueDeserializer`1.Equals(obj)",
            "FindOneAndDeleteOperation`1._hint", "FindOneAndDeleteOperation`1._let", "FindOneAndDeleteOperation`1._projection", "FindOneAndDeleteOperation`1._sort",
            "FindOneAndDeleteOperation`1.Hint", "FindOneAndDeleteOperation`1.Let", "FindOneAndDeleteOperation`1.Projection", "FindOneAndDeleteOperation`1.Sort",
            "FindOneAndReplaceOperation`1._hint", "FindOneAndReplaceOperation`1._let", "FindOneAndReplaceOperation`1._projection", "FindOneAndReplaceOperation`1._sort",
            "FindOneAndReplaceOperation`1.Hint", "FindOneAndReplaceOperation`1.Let", "FindOneAndReplaceOperation`1.Projection", "FindOneAndReplaceOperation`1.Sort",
            "FindOneAndUpdateOperation`1._arrayFilters", "FindOneAndUpdateOperation`1._hint", "FindOneAndUpdateOperation`1._let",
            "FindOneAndUpdateOperation`1._projection", "FindOneAndUpdateOperation`1._sort",
            "FindOneAndUpdateOperation`1.ArrayFilters", "FindOneAndUpdateOperation`1.Hint", "FindOneAndUpdateOperation`1.Let",
            "FindOneAndUpdateOperation`1.Projection", "FindOneAndUpdateOperation`1.Sort"
        };

        [Fact]
        public void Task6_reflection_sweep()
        {
            var nullable = Task6Nullable();
            nullable.Should().HaveCount(46).And.OnlyHaveUniqueItems(); // requests 6, retryable commands 7, find-and-modify base 6, deserializer 1, find-one-and-* 26

            var failures = new List<string>();
            var visited = SweepAll(Task6Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(174); // every reference position of the 14 types (independent of the annotations), counted by hand:
            // WriteRequest 0 (int?/enum members only), InsertRequest 2, DeleteRequest 4, UpdateRequest 10 (6 properties, 2
            // constructor parameters, EnsureUpdateIsValid 2), RetryableInsertCommandOperation 16 (3 fields, 4 properties, 4
            // constructor parameters, CreateCommand 3, CreateCommandPayloads 2), RetryableDeleteCommandOperation 15,
            // DeleteRequestSerializer 3, RetryableUpdateCommandOperation 15, UpdateRequestSerializer 5,
            // FindAndModifyOperationBase 37 (6 fields, 7 properties, 3 constructor parameters, 21 method positions; the bare
            // TResult results are skipped and the operation-name disposer is a struct), FindAndModifyValueDeserializer 4,
            // FindOneAndDeleteOperation 17, FindOneAndReplaceOperation 22, FindOneAndUpdateOperation 24
        }

        [Fact]
        public void Task6_pins()
        {
            // E4: FindAndModifyOperationBase<T> implements IWriteOperation<TResult?> and IRetryableWriteOperation<TResult?> (and
            // through it IExecutableInRetryableWriteContext<TResult?>): raw flag 2 on the type argument of each InterfaceImpl
            foreach (var @interface in new[] { typeof(IWriteOperation<>), typeof(IRetryableWriteOperation<>), typeof(IExecutableInRetryableWriteContext<>) })
            {
                InterfaceImplNullableFlag(typeof(FindAndModifyOperationBase<>), @interface, 1).Should().Be(2, $"FindAndModifyOperationBase : {@interface.Name}<TResult?>");
            }

            // E4: its results are TResult? (findAndModify returns value: null when nothing matched), Task<TResult?> too
            foreach (var name in new[] { "Execute", "ExecuteAttempt" })
            {
                foreach (var method in Methods(typeof(FindAndModifyOperationBase<>), name))
                {
                    NullableFlag(method.ReturnParameter, 0).Should().Be(2, $"FindAndModifyOperationBase.{name} returns TResult?");
                }

                foreach (var method in Methods(typeof(FindAndModifyOperationBase<>), name + "Async"))
                {
                    NullableFlag(method.ReturnParameter, 0).Should().Be(1, $"FindAndModifyOperationBase.{name}Async returns a non-null Task");
                    NullableFlag(method.ReturnParameter, 1).Should().Be(2, $"FindAndModifyOperationBase.{name}Async returns Task<TResult?>");
                }
            }

            // its inner write command, result serializer and the value deserializer carry the caller's bare TResult
            var createOperation = Methods(typeof(FindAndModifyOperationBase<>), "CreateOperation").Single();
            NullableFlag(createOperation.ReturnParameter, 0).Should().Be(1, "CreateOperation returns a non-null WriteCommandOperation<TResult>");
            NullableFlag(createOperation.ReturnParameter, 1).Should().Be(1, "CreateOperation returns WriteCommandOperation<TResult> of a bare TResult");
            NullableFlag(typeof(FindAndModifyOperationBase<>).GetProperty("ResultSerializer"), 1).Should().Be(1, "ResultSerializer is IBsonSerializer<TResult>");
            NullableFlag(Methods(typeof(FindAndModifyValueDeserializer<>), "Deserialize").Single().ReturnParameter, 0).Should().Be(1, "FindAndModifyValueDeserializer.Deserialize returns a bare TResult");

            // E2: the insert/update/delete commands report no operation name; findAndModify reports a literal one
            Property(typeof(FindAndModifyOperationBase<>), "OperationName").ReadState.Should().Be(NullabilityState.NotNull);

            // the guarded inputs stay non-null (no T6 constructor takes an optional argument)
            foreach (var type in Task6Types())
            {
                foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    AssertParameters(constructor);
                }
            }

            // no flow attribute anywhere in the 12 files
            foreach (var type in Task6Types())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)))
                {
                    foreach (var parameter in method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>()))
                    {
                        FlowAttributes(parameter).Should().BeEmpty($"{type.Name}.{method.Name} {parameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void Task6_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Property(typeof(IWriteOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IRetryableWriteOperation<>), "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(IRetryableWriteOperation<>), "ExecuteAttempt").Single(), "context").ReadState.Should().Be(NullabilityState.NotNull);

            // the find-and-modify operations report a literal operation name (a legal narrowing of the interface's string?) and a
            // nullable write concern like the interface's
            foreach (var type in new[] { typeof(FindOneAndDeleteOperation<BsonDocument>), typeof(FindOneAndReplaceOperation<BsonDocument>), typeof(FindOneAndUpdateOperation<BsonDocument>) })
            {
                AssertInterfaceParityWithNarrowedResults(type, typeof(IWriteOperation<BsonDocument>), "get_OperationName");
                AssertInterfaceParity(type, typeof(IRetryableWriteOperation<BsonDocument>));
                AssertInterfaceParity(type, typeof(IExecutableInRetryableWriteContext<BsonDocument>));
            }

            // E2/E3: the insert/update/delete commands report a null operation name like the interface's (no narrowing)
            foreach (var type in new[] { typeof(RetryableInsertCommandOperation<BsonDocument>), typeof(RetryableDeleteCommandOperation), typeof(RetryableUpdateCommandOperation) })
            {
                AssertInterfaceParity(type, typeof(IWriteOperation<BsonDocument>));
                AssertInterfaceParity(type, typeof(IRetryableWriteOperation<BsonDocument>));
                Property(type, "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            }
        }

        [Fact]
        public void Task6_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(FindAndModifyOperationBase<>)).Should().Be(3); // Execute (binding), Execute (context), ExecuteAttempt
            foreach (var type in Task6Types().Where(t => t != typeof(FindAndModifyOperationBase<>)))
            {
                AssertAsyncTwinParity(type).Should().Be(0, type.Name);
            }
        }

        [Fact]
        public void Write_requests_start_without_their_optional_members_and_their_serializers_omit_them()
        {
            // E11: the delete and update requests' optional members start null and the private request serializers write them
            // only when they are set (the wire shape of the deletes/updates payload documents)
            var filter = new BsonDocument("x", 1);
            var update = new BsonDocument("$set", new BsonDocument("y", 2));
            var updateRequest = new UpdateRequest(UpdateType.Update, filter, update);
            new object[] { updateRequest.Collation, updateRequest.Hint, updateRequest.Sort, updateRequest.ArrayFilters, updateRequest.CorrelationId }.Should().OnlyContain(x => x == null);
            var deleteRequest = new DeleteRequest(filter);
            new object[] { deleteRequest.Collation, deleteRequest.Hint, deleteRequest.CorrelationId }.Should().OnlyContain(x => x == null);
            deleteRequest.Limit.Should().Be(1);
            new InsertRequest(filter).CorrelationId.Should().NotHaveValue();

            var deleteSerializer = (IBsonSerializer<DeleteRequest>)Nested(typeof(RetryableDeleteCommandOperation), "DeleteRequestSerializer").GetField("Instance").GetValue(null);
            SerializeRequest(deleteSerializer, deleteRequest).Should().Be(new BsonDocument { { "q", filter }, { "limit", 1 } });
            SerializeRequest(deleteSerializer, new DeleteRequest(filter) { Collation = new Collation("en"), Hint = "x_1", Limit = 0 })
                .Should().Be(new BsonDocument { { "q", filter }, { "limit", 0 }, { "collation", new BsonDocument("locale", "en") }, { "hint", "x_1" } });

            var updateSerializer = (IBsonSerializer<UpdateRequest>)Nested(typeof(RetryableUpdateCommandOperation), "UpdateRequestSerializer").GetField("Instance").GetValue(null);
            SerializeRequest(updateSerializer, updateRequest).Should().Be(new BsonDocument { { "q", filter }, { "u", update } });
            var arrayFilter = new BsonDocument("e.v", 1);
            var fullUpdate = new UpdateRequest(UpdateType.Update, filter, update)
            {
                IsMulti = true,
                IsUpsert = true,
                Collation = new Collation("en"),
                ArrayFilters = new[] { arrayFilter },
                Hint = "x_1",
                Sort = new BsonDocument("z", -1)
            };
            SerializeRequest(updateSerializer, fullUpdate).Should().Be(new BsonDocument
            {
                { "q", filter }, { "u", update }, { "multi", true }, { "upsert", true }, { "collation", new BsonDocument("locale", "en") },
                { "arrayFilters", new BsonArray { arrayFilter } }, { "hint", "x_1" }, { "sort", new BsonDocument("z", -1) }
            });
        }

        private static BsonDocument SerializeRequest<TRequest>(IBsonSerializer<TRequest> serializer, TRequest request)
        {
            using var stream = new MemoryStream();
            using (var writer = new BsonBinaryWriter(stream))
            {
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), request);
            }

            using var reader = new BsonBinaryReader(new MemoryStream(stream.ToArray()));
            return BsonDocumentSerializer.Instance.Deserialize(BsonDeserializationContext.CreateRoot(reader));
        }

        [Fact]
        public void Retryable_write_commands_report_no_operation_name_and_omit_their_optional_members_from_their_commands()
        {
            // E2: the insert/update/delete commands report no operation name; E1a/E13: let and bypassDocumentValidation start
            // null, and the commands add them (and txnNumber) only when set; an acknowledged (server default) write concern and
            // a plain session send no writeConcern and no readConcern
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();
            BsonDocument CreateCommand(RetryableWriteCommandOperationBase operation, long? transactionNumber) =>
                (BsonDocument)operation.GetType().GetMethod("CreateCommand", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(operation, new object[] { operationContext, connectionDescription, transactionNumber });

            var insert = new RetryableInsertCommandOperation<BsonDocument>(collectionNamespace, new BatchableSource<BsonDocument>(new List<BsonDocument>()), BsonDocumentSerializer.Instance, settings);
            insert.OperationName.Should().BeNull();
            insert.BypassDocumentValidation.Should().NotHaveValue();
            CreateCommand(insert, null).Should().Be(new BsonDocument { { "insert", "c" }, { "ordered", true } });
            insert.BypassDocumentValidation = true;
            insert.Comment = "note";
            insert.WriteConcern = WriteConcern.WMajority;
            CreateCommand(insert, 5L).Should().Be(new BsonDocument
            {
                { "insert", "c" }, { "ordered", true }, { "bypassDocumentValidation", true }, { "comment", "note" },
                { "writeConcern", new BsonDocument("w", "majority") }, { "txnNumber", 5L }
            });

            var delete = new RetryableDeleteCommandOperation(collectionNamespace, new BatchableSource<DeleteRequest>(new List<DeleteRequest>()), settings);
            delete.OperationName.Should().BeNull();
            delete.Let.Should().BeNull();
            CreateCommand(delete, null).Should().Be(new BsonDocument { { "delete", "c" }, { "ordered", true } });
            delete.Let = new BsonDocument("v", 1);
            delete.IsOrdered = false;
            CreateCommand(delete, 5L).Should().Be(new BsonDocument { { "delete", "c" }, { "ordered", false }, { "txnNumber", 5L }, { "let", new BsonDocument("v", 1) } });

            var update = new RetryableUpdateCommandOperation(collectionNamespace, new BatchableSource<UpdateRequest>(new List<UpdateRequest>()), settings);
            update.OperationName.Should().BeNull();
            update.Let.Should().BeNull();
            update.BypassDocumentValidation.Should().NotHaveValue();
            CreateCommand(update, null).Should().Be(new BsonDocument { { "update", "c" }, { "ordered", true } });
            update.BypassDocumentValidation = false;
            update.Let = new BsonDocument("v", 1);
            CreateCommand(update, 5L).Should().Be(new BsonDocument
            {
                { "update", "c" }, { "ordered", true }, { "bypassDocumentValidation", false }, { "txnNumber", 5L }, { "let", new BsonDocument("v", 1) }
            });
        }

        [Fact]
        public void Find_and_modify_operations_start_without_their_optional_members_and_omit_them_from_their_commands()
        {
            // E1a: the collation, comment, write concern, hint, let, projection, sort and array filters start null and the
            // findAndModify commands add them only when set (the E13 factories run only when their condition holds); a null
            // write concern sends none (the server default)
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();
            var filter = new BsonDocument("x", 1);
            var resultSerializer = new FindAndModifyValueDeserializer<BsonDocument>(BsonDocumentSerializer.Instance);

            var delete = new FindOneAndDeleteOperation<BsonDocument>(collectionNamespace, filter, resultSerializer, settings);
            new object[] { delete.Collation, delete.Comment, delete.WriteConcern, delete.Hint, delete.Let, delete.Projection, delete.Sort }.Should().OnlyContain(x => x == null);
            delete.OperationName.Should().Be("findAndModify");
            delete.CreateCommand(operationContext, connectionDescription, transactionNumber: null).Should().Be(new BsonDocument
            {
                { "findAndModify", "c" }, { "query", filter }, { "remove", true }
            });
            delete.Sort = new BsonDocument("s", 1);
            delete.Projection = new BsonDocument("p", 1);
            delete.MaxTime = TimeSpan.FromSeconds(1);
            delete.WriteConcern = WriteConcern.WMajority;
            delete.Collation = new Collation("en");
            delete.Comment = "note";
            delete.Hint = "x_1";
            delete.Let = new BsonDocument("v", 1);
            delete.CreateCommand(operationContext, connectionDescription, transactionNumber: 5L).Should().Be(new BsonDocument
            {
                { "findAndModify", "c" }, { "query", filter }, { "remove", true }, { "sort", new BsonDocument("s", 1) }, { "fields", new BsonDocument("p", 1) },
                { "maxTimeMS", 1000 }, { "writeConcern", new BsonDocument("w", "majority") }, { "collation", new BsonDocument("locale", "en") },
                { "comment", "note" }, { "hint", "x_1" }, { "txnNumber", 5L }, { "let", new BsonDocument("v", 1) }
            });

            var replacement = new BsonDocument("y", 2);
            var replace = new FindOneAndReplaceOperation<BsonDocument>(collectionNamespace, filter, replacement, resultSerializer, settings);
            new object[] { replace.Collation, replace.Comment, replace.WriteConcern, replace.Hint, replace.Let, replace.Projection, replace.Sort }.Should().OnlyContain(x => x == null);
            replace.CreateCommand(operationContext, connectionDescription, transactionNumber: null).Should().Be(new BsonDocument
            {
                { "findAndModify", "c" }, { "query", filter }, { "update", replacement }
            });
            replace.ReturnDocument = ReturnDocument.After;
            replace.IsUpsert = true;
            replace.BypassDocumentValidation = true;
            replace.Collation = new Collation("en");
            replace.CreateCommand(operationContext, connectionDescription, transactionNumber: null).Should().Be(new BsonDocument
            {
                { "findAndModify", "c" }, { "query", filter }, { "update", replacement }, { "new", true }, { "upsert", true },
                { "bypassDocumentValidation", true }, { "collation", new BsonDocument("locale", "en") }
            });

            var update = new BsonDocument("$set", new BsonDocument("y", 2));
            var updateOperation = new FindOneAndUpdateOperation<BsonDocument>(collectionNamespace, filter, update, resultSerializer, settings);
            new object[] { updateOperation.ArrayFilters, updateOperation.Collation, updateOperation.Comment, updateOperation.WriteConcern, updateOperation.Hint, updateOperation.Let, updateOperation.Projection, updateOperation.Sort }
                .Should().OnlyContain(x => x == null);
            updateOperation.CreateCommand(operationContext, connectionDescription, transactionNumber: null).Should().Be(new BsonDocument
            {
                { "findAndModify", "c" }, { "query", filter }, { "update", update }
            });
            var arrayFilter = new BsonDocument("e.v", 1);
            updateOperation.ArrayFilters = new[] { arrayFilter };
            updateOperation.BypassDocumentValidation = false;
            updateOperation.MaxTime = TimeSpan.FromSeconds(2);
            updateOperation.CreateCommand(operationContext, connectionDescription, transactionNumber: null).Should().Be(new BsonDocument
            {
                { "findAndModify", "c" }, { "query", filter }, { "update", update }, { "maxTimeMS", 2000 }, { "bypassDocumentValidation", false },
                { "arrayFilters", new BsonArray { arrayFilter } }
            });
        }

        [Fact]
        public void FindAndModifyValueDeserializer_returns_default_when_nothing_matched()
        {
            // E4: value: null (no document matched, or ReturnDocument.Before of an upsert that inserted) and a missing value both
            // deserialize to default, the reason for the TResult? results
            var deserializer = new FindAndModifyValueDeserializer<BsonDocument>(BsonDocumentSerializer.Instance);
            BsonDocument Deserialize(BsonDocument reply)
            {
                using var reader = new BsonDocumentReader(reply);
                return deserializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
            }

            Deserialize(new BsonDocument { { "value", BsonNull.Value }, { "ok", 1 } }).Should().BeNull();
            Deserialize(new BsonDocument("ok", 1)).Should().BeNull();
            Deserialize(new BsonDocument { { "value", new BsonDocument("a", 1) }, { "ok", 1 } }).Should().Be(new BsonDocument("a", 1));

            deserializer.Equals(null).Should().BeFalse();
            deserializer.Equals(new FindAndModifyValueDeserializer<BsonDocument>(BsonDocumentSerializer.Instance)).Should().BeTrue();
        }

        // ---- Task 7: bulk write results and errors, the bulk operations and client bulk write ----

        // every type declared in the 12 Task 7 files (BulkInsertOperation.cs also declares its private request serializer,
        // BulkMixedWriteOperation.cs its private Batch, BatchHelper and BatchHelper.WriteRequestWithIndex,
        // ClientBulkWriteOperation.cs its private BulkWriteRawResult; compiler-generated closures, iterators and async state
        // machines are skipped)
        private static Type[] Task7Types() => new[]
        {
            typeof(BulkWriteOperationError), typeof(BulkWriteConcernError), typeof(BulkWriteOperationUpsert), typeof(MongoBulkWriteOperationException),
            typeof(BulkWriteBatchResult), typeof(BulkWriteBatchResultCombiner), typeof(BulkWriteOperationResultConverter),
            typeof(BulkInsertOperation), Nested(typeof(BulkInsertOperation), "InsertRequestSerializer"), typeof(BulkDeleteOperation), typeof(BulkUpdateOperation),
            typeof(BulkMixedWriteOperation), Nested(typeof(BulkMixedWriteOperation), "Batch"), Nested(typeof(BulkMixedWriteOperation), "BatchHelper"),
            Nested(Nested(typeof(BulkMixedWriteOperation), "BatchHelper"), "WriteRequestWithIndex"),
            typeof(ClientBulkWriteOperation), Nested(typeof(ClientBulkWriteOperation), "BulkWriteRawResult")
        };

        // the nullable reference positions: E10, the optional error details and code name (the replies' errInfo and codeName
        // are optional), the write concern error of a batch result and of the bulk exception (null unless the reply carried
        // one), the batch result's inputs (no response for an unacknowledged write, no write concern exception, no bulk
        // exception), the combiner's connection id (the 1g base passes channel?.ConnectionDescription.ConnectionId) and the
        // converter's write concern result (null for an unacknowledged result); E1a, the optional let/comment members and
        // backing fields and BulkMixedWriteOperation's defaulted operation name; E14, the private Batch members its single
        // creator fills after construction (Result after the batch has been yielded); E9, ClientBulkWriteOperation's options
        // (every read is options?.), let, its null individual-results cursor and partial result, and the raw result's top-level
        // exception. BulkMixedWriteOperation.WriteConcern is guarded and stays non-null (Task7_guarded_write_concern_setter...)
        private static string[] Task7Nullable() => new[]
        {
            "BulkWriteOperationError._details", "BulkWriteOperationError.Details", "BulkWriteOperationError..ctor(details)",
            "BulkWriteConcernError._codeName", "BulkWriteConcernError._details", "BulkWriteConcernError.CodeName", "BulkWriteConcernError.Details",
            "BulkWriteConcernError..ctor(codeName)", "BulkWriteConcernError..ctor(details)",
            "MongoBulkWriteOperationException._writeConcernError", "MongoBulkWriteOperationException.WriteConcernError",
            "MongoBulkWriteOperationException..ctor(writeConcernError)", "MongoBulkWriteOperationException.FormatMessage(writeConcernError)",
            "BulkWriteBatchResult.Create(writeCommandResponse)", "BulkWriteBatchResult.Create(writeConcernException)", "BulkWriteBatchResult.Create(exception)",
            "BulkWriteBatchResult.CreateUpserts(writeCommandResponse)", "BulkWriteBatchResult.CreateWriteConcernError(writeCommandResponse)",
            "BulkWriteBatchResult.CreateWriteConcernError(writeConcernException)", "BulkWriteBatchResult.CreateWriteConcernError()",
            "BulkWriteBatchResult.CreateWriteErrors(writeCommandResponse)", "BulkWriteBatchResult._writeConcernError", "BulkWriteBatchResult.WriteConcernError",
            "BulkWriteBatchResult..ctor(writeConcernError)",
            "BulkWriteBatchResultCombiner.CombineWriteConcernErrors()", "BulkWriteBatchResultCombiner.CreateResultOrThrowIfHasErrors(connectionId)",
            "BulkWriteOperationResultConverter.ToWriteConcernResult()", "BulkWriteOperationResultConverter.ToWriteConcernResult(bulkWriteException)",
            "BulkDeleteOperation._let", "BulkDeleteOperation.Let",
            "BulkUpdateOperation._let", "BulkUpdateOperation.Let",
            "BulkMixedWriteOperation._comment", "BulkMixedWriteOperation._let", "BulkMixedWriteOperation._operationName",
            "BulkMixedWriteOperation.Comment", "BulkMixedWriteOperation.Let", "BulkMixedWriteOperation..ctor(operationName)",
            "Batch.Requests", "Batch.IndexMap", "Batch.WriteConcern", "Batch.Result",
            "ClientBulkWriteOperation._let", "ClientBulkWriteOperation..ctor(options)", "ClientBulkWriteOperation.GetIndividualResultsCursor()",
            "ClientBulkWriteOperation.ToClientBulkWriteResult()",
            "BulkWriteRawResult.TopLevelException"
        };

        // nested nullable positions: the 1g base's CreateBatchOperation returns an IRetryableWriteOperation<BsonDocument?> (the
        // retryable insert/update/delete commands return null for an unacknowledged write, E3), copied by the three overrides;
        // E9, ClientBulkWriteOperation's ids map (Dictionary<int, object?>, the 2d ClientBulkWriteOpsCommandMessageSection type)
        private static readonly string[] __task7NullableNested =
        {
            "BulkInsertOperation.CreateBatchOperation() nested BsonDocument is Nullable",
            "BulkDeleteOperation.CreateBatchOperation() nested BsonDocument is Nullable",
            "BulkUpdateOperation.CreateBatchOperation() nested BsonDocument is Nullable",
            "ClientBulkWriteOperation._idsMap nested Object is Nullable"
        };

        [Fact]
        public void Task7_reflection_sweep()
        {
            var nullable = Task7Nullable();
            nullable.Should().HaveCount(47).And.OnlyHaveUniqueItems(); // errors 9, exception 4, batch result 11, combiner 2, converter 2, unmixed 4, mixed 6, Batch 4, client bulk write 5

            var failures = new List<string>();
            var visited = SweepAll(Task7Types(), nullable, failures);

            failures.Should().BeEquivalentTo(__task7NullableNested);
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(237); // every reference position of the 17 types (independent of the annotations), counted by hand:
            // BulkWriteOperationError 8, BulkWriteConcernError 17 (4 fields, 4 properties, 3 constructors with 2, 3 and 4
            // reference parameters), BulkWriteOperationUpsert 5, MongoBulkWriteOperationException 16, BulkWriteBatchResult 43 (9 fields
            // including the 3 static empty lists, 6 properties, 28 method and constructor positions), BulkWriteBatchResultCombiner
            // 15, BulkWriteOperationResultConverter 8, BulkInsertOperation 6, InsertRequestSerializer 5, BulkDeleteOperation 8,
            // BulkUpdateOperation 8, BulkMixedWriteOperation 45 (7 fields, 7 properties, 23 method positions, 2 constructors
            // with 4 reference parameters each; the operation-id disposer is a struct), Batch 4, BatchHelper 9,
            // WriteRequestWithIndex 1, ClientBulkWriteOperation 33 (3 fields, OperationName, 26 method positions, 3 reference
            // constructor parameters; RenderArgs is a struct), BulkWriteRawResult 6
        }

        [Fact]
        public void Task7_pins()
        {
            // the bulk operations' results are non-null (raw flag 1 on the InterfaceImpl type argument)
            InterfaceImplNullableFlag(typeof(BulkMixedWriteOperation), typeof(IWriteOperation<>), 1).Should().Be(1, "BulkMixedWriteOperation : IWriteOperation<BulkWriteOperationResult>");
            InterfaceImplNullableFlag(typeof(ClientBulkWriteOperation), typeof(IWriteOperation<>), 1).Should().Be(1, "ClientBulkWriteOperation : IWriteOperation<ClientBulkWriteResult>");

            // E3 through the 1g base: CreateBatchOperation returns a non-null IRetryableWriteOperation<BsonDocument?>, and the
            // three overrides copy it
            foreach (var type in new[] { typeof(BulkUnmixedWriteOperationBase<>), typeof(BulkInsertOperation), typeof(BulkDeleteOperation), typeof(BulkUpdateOperation) })
            {
                var createBatchOperation = Methods(type, "CreateBatchOperation").Single();
                NullableFlag(createBatchOperation.ReturnParameter, 0).Should().Be(1, $"{type.Name}.CreateBatchOperation returns a non-null operation");
                NullableFlag(createBatchOperation.ReturnParameter, 1).Should().Be(2, $"{type.Name}.CreateBatchOperation returns IRetryableWriteOperation<BsonDocument?>");
            }

            // E9: the ids map is the 2d Dictionary<int, object?> (SetDocumentIdIfMissing returns object?)
            var idsMap = typeof(ClientBulkWriteOperation).GetField("_idsMap", BindingFlags.NonPublic | BindingFlags.Instance);
            NullableFlag(idsMap, 0).Should().Be(1, "_idsMap is a non-null dictionary");
            NullableFlag(idsMap, 1).Should().Be(2, "_idsMap is Dictionary<int, object?>");

            // the operation names are literal (a null operation name falls back to "bulkWrite")
            Property(typeof(BulkMixedWriteOperation), "OperationName").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ClientBulkWriteOperation), "OperationName").ReadState.Should().Be(NullabilityState.NotNull);
            // E10: the batch result's processed/unprocessed requests, upserts, write errors and index map stay non-null
            foreach (var name in new[] { "IndexMap", "ProcessedRequests", "UnprocessedRequests", "Upserts", "WriteErrors" })
            {
                Property(typeof(BulkWriteBatchResult), name).ReadState.Should().Be(NullabilityState.NotNull, $"BulkWriteBatchResult.{name}");
            }

            // the inputs: only the optional ones are nullable
            var optional = new Dictionary<Type, string[]>
            {
                [typeof(BulkWriteOperationError)] = new[] { "details" },
                [typeof(MongoBulkWriteOperationException)] = new[] { "writeConcernError" },
                [typeof(BulkWriteBatchResult)] = new[] { "writeConcernError" },
                [typeof(BulkMixedWriteOperation)] = new[] { "operationName" },
                [typeof(ClientBulkWriteOperation)] = new[] { "options" }
            };
            foreach (var type in Task7Types())
            {
                foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (type == typeof(BulkWriteConcernError))
                    {
                        AssertParameters(constructor, constructor.GetParameters().Length == 3 ? new[] { "details" } : new[] { "codeName", "details" });
                    }
                    else
                    {
                        AssertParameters(constructor, optional.TryGetValue(type, out var names) ? names : Array.Empty<string>());
                    }
                }
            }

            AssertParameters(Methods(typeof(BulkWriteBatchResultCombiner), "CreateResultOrThrowIfHasErrors").Single(), "connectionId");
            AssertParameters(Methods(typeof(BulkWriteBatchResultCombiner), "CreateBulkWriteException").Single());
            AssertParameters(Methods(typeof(BulkWriteOperationResultConverter), "ToWriteConcernException").Single());

            // no flow attribute anywhere in the 12 files
            foreach (var type in Task7Types())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)))
                {
                    foreach (var parameter in method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>()))
                    {
                        FlowAttributes(parameter).Should().BeEmpty($"{type.Name}.{method.Name} {parameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void Task7_guarded_write_concern_setter_rejects_null()
        {
            // E1b: BulkMixedWriteOperation.WriteConcern stays non-null (guard wins) with its WriteConcern.Acknowledged default
            var operation = new BulkMixedWriteOperation(new CollectionNamespace("d", "c"), new WriteRequest[] { new InsertRequest(new BsonDocument("x", 1)) }, new MessageEncoderSettings());
            var info = Property(typeof(BulkMixedWriteOperation), "WriteConcern");
            info.ReadState.Should().Be(NullabilityState.NotNull);
            info.WriteState.Should().Be(NullabilityState.NotNull);
            operation.WriteConcern.Should().BeSameAs(WriteConcern.Acknowledged);
            Record.Exception(() => operation.WriteConcern = null).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            operation.WriteConcern = WriteConcern.WMajority;
            operation.WriteConcern.Should().BeSameAs(WriteConcern.WMajority);
        }

        [Fact]
        public void Task7_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Property(typeof(IWriteOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IRetryableWriteOperation<>), "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(IExecutableInRetryableWriteContext<>), "Execute").Single(), "context").ReadState.Should().Be(NullabilityState.NotNull);

            // the bulk operations report a literal operation name (a legal narrowing of the interface's string?)
            AssertInterfaceParityWithNarrowedResults(typeof(BulkMixedWriteOperation), typeof(IWriteOperation<BulkWriteOperationResult>), "get_OperationName");
            foreach (var type in new[] { typeof(BulkInsertOperation), typeof(BulkDeleteOperation), typeof(BulkUpdateOperation) })
            {
                AssertInterfaceParityWithNarrowedResults(type, typeof(IWriteOperation<BulkWriteOperationResult>), "get_OperationName");
                AssertInterfaceParity(type, typeof(IExecutableInRetryableWriteContext<BulkWriteOperationResult>));
            }

            AssertInterfaceParityWithNarrowedResults(typeof(ClientBulkWriteOperation), typeof(IWriteOperation<ClientBulkWriteResult>), "get_OperationName");
            AssertInterfaceParityWithNarrowedResults(typeof(ClientBulkWriteOperation), typeof(IWriteOperation<BsonDocument>), "get_OperationName");
            // its write concern is nullable like the interface's (options?.WriteConcern; MongoClient fills in the client's)
            AssertInterfaceParity(typeof(ClientBulkWriteOperation), typeof(IRetryableWriteOperation<BsonDocument>));
        }

        [Fact]
        public void Task7_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(BulkMixedWriteOperation)).Should().Be(2); // Execute (binding), ExecuteBatch
            AssertAsyncTwinParity(typeof(ClientBulkWriteOperation)).Should().Be(1); // Execute (binding)
            foreach (var type in Task7Types().Where(t => t != typeof(BulkMixedWriteOperation) && t != typeof(ClientBulkWriteOperation)))
            {
                AssertAsyncTwinParity(type).Should().Be(0, type.Name);
            }
        }

        [Fact]
        public void Bulk_write_errors_and_exceptions_leave_their_optional_members_null()
        {
            // E10: a write error without errInfo and a write concern error without codeName/errInfo; the short constructors
            // pass null for both
            var writeError = new BulkWriteOperationError(2, 11000, "dup", null);
            writeError.Details.Should().BeNull();
            writeError.Category.Should().Be(ServerErrorCategory.DuplicateKey);
            var mapped = writeError.WithMappedIndex(new IndexMap.RangeBased(0, 5, 3));
            mapped.Index.Should().Be(7);
            mapped.Details.Should().BeNull();
            mapped.Message.Should().Be("dup");

            var shortConcernError = new BulkWriteConcernError(64, "timeout", null);
            shortConcernError.CodeName.Should().BeNull();
            shortConcernError.Details.Should().BeNull();
            shortConcernError.ErrorLabels.Should().BeEmpty();
            var concernError = new BulkWriteConcernError(64, null, "timeout", null);
            concernError.CodeName.Should().BeNull();
            concernError.Details.Should().BeNull();
            Record.Exception(() => new BulkWriteConcernError(64, null, "timeout", null, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("errorLabels");

            // a bulk exception without a write concern error: no labels, and the message lists only the write errors
            var connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
            var result = new BulkWriteOperationResult.Acknowledged(1, 0, 0, 0, 0, Array.Empty<WriteRequest>(), Array.Empty<BulkWriteOperationUpsert>());
            var exception = new MongoBulkWriteOperationException(connectionId, result, new[] { writeError }, null, Array.Empty<WriteRequest>());
            exception.WriteConcernError.Should().BeNull();
            exception.ErrorLabels.Should().BeEmpty();
            exception.Message.Should().Be("A bulk write operation resulted in one or more errors." + Environment.NewLine + "  dup");
            var withConcernError = new MongoBulkWriteOperationException(connectionId, result, Array.Empty<BulkWriteOperationError>(), new BulkWriteConcernError(64, "WriteConcernFailed", "timeout", null, new[] { "RetryableWriteError" }), Array.Empty<WriteRequest>());
            withConcernError.ErrorLabels.Should().Equal("RetryableWriteError");
            withConcernError.Message.Should().Be("A bulk write operation resulted in one or more errors." + Environment.NewLine + "  timeout");
            Record.Exception(() => new MongoBulkWriteOperationException(null, result, new[] { writeError }, null, Array.Empty<WriteRequest>())).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("connectionId");
        }

        [Fact]
        public void BulkWriteBatchResult_without_a_response_or_a_write_concern_error_has_no_write_concern_error()
        {
            // E10: an unacknowledged batch has no response and no write concern exception
            var requests = new WriteRequest[] { new UpdateRequest(UpdateType.Update, new BsonDocument("x", 1), new BsonDocument("$set", new BsonDocument("y", 2))) };
            var indexMap = new IndexMap.RangeBased(0, 0, 1);
            var empty = BulkWriteBatchResult.Create(true, requests, null, indexMap, null);
            empty.WriteConcernError.Should().BeNull();
            empty.HasWriteConcernError.Should().BeFalse();
            empty.HasWriteErrors.Should().BeFalse();
            empty.Upserts.Should().BeEmpty();
            empty.UnprocessedRequests.Should().BeEmpty();
            empty.ProcessedRequests.Should().Equal(requests);
            empty.MatchedCount.Should().Be(0);
            empty.ModifiedCount.Should().NotHaveValue(); // no nModified without a response
            empty.IndexMap.Should().BeSameAs(indexMap);

            // a reply whose write error has no errInfo and whose write concern error has no codeName/errInfo
            var reply = new BsonDocument
            {
                { "ok", 1 }, { "n", 1 }, { "nModified", 1 },
                { "writeErrors", new BsonArray { new BsonDocument { { "index", 0 }, { "code", 11000 }, { "errmsg", "dup" } } } },
                { "writeConcernError", new BsonDocument { { "code", 64 }, { "errmsg", "timeout" } } }
            };
            var withErrors = BulkWriteBatchResult.Create(true, requests, reply, indexMap, null);
            withErrors.WriteErrors.Should().ContainSingle().Which.Details.Should().BeNull();
            withErrors.WriteConcernError.CodeName.Should().BeNull();
            withErrors.WriteConcernError.Details.Should().BeNull();
            withErrors.WriteConcernError.ErrorLabels.Should().BeEmpty();
            withErrors.ModifiedCount.Should().Be(1);

            // the conversion of an unmixed batch's result without a bulk exception
            var acknowledged = new BulkWriteOperationResult.Acknowledged(1, 1, 0, 0, null, requests, Array.Empty<BulkWriteOperationUpsert>());
            var converted = BulkWriteBatchResult.Create(acknowledged, null, indexMap);
            converted.WriteConcernError.Should().BeNull();
            converted.WriteErrors.Should().BeEmpty();
            converted.UnprocessedRequests.Should().BeEmpty();
            converted.MatchedCount.Should().Be(1);
            converted.ModifiedCount.Should().NotHaveValue();
        }

        [Fact]
        public void BulkWriteBatchResultCombiner_accepts_a_null_connection_id_when_there_is_nothing_to_throw()
        {
            // E10: the 1g base passes channel?.ConnectionDescription.ConnectionId, which is null when no channel was acquired for
            // the last batch (including a failed server selection on retry); the combiner then throws
            // ArgumentNullException("connectionId") (pinned below), so the bulk exception's constructor guards it
            var requests = new WriteRequest[] { new InsertRequest(new BsonDocument("x", 1)) };
            var indexMap = new IndexMap.RangeBased(0, 0, 1);
            var clean = BulkWriteBatchResult.Create(false, requests, new BsonDocument { { "ok", 1 }, { "n", 1 } }, indexMap, null);
            var result = new BulkWriteBatchResultCombiner(new[] { clean }, isAcknowledged: true).CreateResultOrThrowIfHasErrors(null, Array.Empty<WriteRequest>());
            result.Should().BeOfType<BulkWriteOperationResult.Acknowledged>();
            result.InsertedCount.Should().Be(1);
            new BulkWriteBatchResultCombiner(Array.Empty<BulkWriteBatchResult>(), isAcknowledged: true).CreateResultOrThrowIfHasErrors(null, Array.Empty<WriteRequest>()).ProcessedRequests.Should().BeEmpty();

            var failed = BulkWriteBatchResult.Create(false, requests, new BsonDocument { { "ok", 1 }, { "n", 0 }, { "writeErrors", new BsonArray { new BsonDocument { { "index", 0 }, { "code", 11000 }, { "errmsg", "dup" } } } } }, indexMap, null);
            var connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
            var exception = Record.Exception(() => new BulkWriteBatchResultCombiner(new[] { failed }, isAcknowledged: true).CreateResultOrThrowIfHasErrors(connectionId, Array.Empty<WriteRequest>()));
            var bulkException = exception.Should().BeOfType<MongoBulkWriteOperationException>().Subject;
            bulkException.WriteConcernError.Should().BeNull();
            bulkException.ConnectionId.Should().BeSameAs(connectionId);
            Record.Exception(() => new BulkWriteBatchResultCombiner(new[] { failed }, isAcknowledged: true).CreateResultOrThrowIfHasErrors(null, Array.Empty<WriteRequest>()))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("connectionId");
        }

        [Fact]
        public void BulkWriteOperationResultConverter_returns_no_write_concern_result_for_an_unacknowledged_result()
        {
            // E10: ToWriteConcernResult returns null for an unacknowledged result, and a legacy getLastError-style response
            // otherwise (the upserted id is added only for an update with an upsert)
            var converter = new BulkWriteOperationResultConverter();
            var update = new UpdateRequest(UpdateType.Update, new BsonDocument("x", 1), new BsonDocument("$set", new BsonDocument("y", 2)));
            converter.ToWriteConcernResult(new BulkWriteOperationResult.Unacknowledged(1, new WriteRequest[] { update })).Should().BeNull();
            converter.ToWriteConcernResult(new BulkWriteOperationResult.Acknowledged(1, 0, 0, 1, null, new WriteRequest[] { new InsertRequest(new BsonDocument()) }, Array.Empty<BulkWriteOperationUpsert>()))
                .Response.Should().Be(new BsonDocument { { "ok", 1 }, { "n", 0L } });
            converter.ToWriteConcernResult(new BulkWriteOperationResult.Acknowledged(1, 0, 0, 0, 0, new WriteRequest[] { update }, Array.Empty<BulkWriteOperationUpsert>()))
                .Response.Should().Be(new BsonDocument { { "ok", 1 }, { "n", 0L }, { "updatedExisting", false } });
            converter.ToWriteConcernResult(new BulkWriteOperationResult.Acknowledged(1, 0, 0, 0, 0, new WriteRequest[] { update }, new[] { new BulkWriteOperationUpsert(0, 7) }))
                .Response.Should().Be(new BsonDocument { { "ok", 1 }, { "n", 1L }, { "updatedExisting", false }, { "upserted", 7 } });

            // a bulk exception with a write error (no details) becomes a write concern exception carrying its result
            var connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
            var result = new BulkWriteOperationResult.Acknowledged(1, 0, 0, 0, 0, new WriteRequest[] { new InsertRequest(new BsonDocument()) }, Array.Empty<BulkWriteOperationUpsert>());
            var bulkException = new MongoBulkWriteOperationException(connectionId, result, new[] { new BulkWriteOperationError(0, 2, "bad", null) }, null, Array.Empty<WriteRequest>());
            var exception = converter.ToWriteConcernException(connectionId, bulkException);
            var writeConcernException = exception.Should().BeOfType<MongoWriteConcernException>().Subject;
            writeConcernException.WriteConcernResult.Response.Should().Be(new BsonDocument { { "ok", 1 }, { "code", 2 }, { "err", "bad" }, { "n", 0L } });
            writeConcernException.Data["results"].Should().BeOfType<List<WriteConcernResult>>().Which.Should().ContainSingle().Which.Should().BeSameAs(writeConcernException.WriteConcernResult);
        }

        [Fact]
        public void Bulk_write_operations_start_without_their_optional_members()
        {
            // E1a: the optional comment and let members start null; a null operation name falls back to "bulkWrite"
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();
            var mixed = new BulkMixedWriteOperation(collectionNamespace, new WriteRequest[] { new InsertRequest(new BsonDocument("x", 1)) }, settings);
            mixed.Comment.Should().BeNull();
            mixed.Let.Should().BeNull();
            mixed.OperationName.Should().Be("bulkWrite");
            new BulkMixedWriteOperation(collectionNamespace, new List<WriteRequest> { new InsertRequest(new BsonDocument("x", 1)) }, settings, "insert").OperationName.Should().Be("insert");
            new BulkDeleteOperation(collectionNamespace, new[] { new DeleteRequest(new BsonDocument("x", 1)) }, settings).Let.Should().BeNull();
            new BulkUpdateOperation(collectionNamespace, new[] { new UpdateRequest(UpdateType.Update, new BsonDocument("x", 1), new BsonDocument("$set", new BsonDocument("y", 2))) }, settings).Let.Should().BeNull();

            // the private insert request serializer writes the document as is (bare base, like the T6 request serializers)
            var insertSerializer = (IBsonSerializer<InsertRequest>)Nested(typeof(BulkInsertOperation), "InsertRequestSerializer").GetField("Instance").GetValue(null);
            SerializeRequest(insertSerializer, new InsertRequest(new BsonDocument { { "_id", 1 }, { "x", 2 } })).Should().Be(new BsonDocument { { "_id", 1 }, { "x", 2 } });
        }

        [Fact]
        public void ClientBulkWriteOperation_starts_without_a_write_concern_or_comment_and_omits_them_from_its_command()
        {
            // E9: null options leave the write concern, comment and let null (MongoClient then sets the client's write concern),
            // and the command adds them (and bypassDocumentValidation, txnNumber) only when set
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var models = new BulkWriteModel[] { new BulkWriteInsertOneModel<BsonDocument>("d.c", new BsonDocument("_id", 1)) };
            var renderArgs = new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry);
            var settings = new MessageEncoderSettings();
            BsonDocument CreateCommand(ClientBulkWriteOperation operation, long? transactionNumber) =>
                (BsonDocument)typeof(ClientBulkWriteOperation).GetMethod("CreateCommand", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(operation, new object[] { operationContext, connectionDescription, transactionNumber });

            var operation = new ClientBulkWriteOperation(models, null, settings, renderArgs);
            operation.WriteConcern.Should().BeNull();
            operation.Comment.Should().BeNull();
            operation.IsOrdered.Should().BeTrue();
            operation.OperationName.Should().Be("bulkWrite");
            CreateCommand(operation, null).Should().Be(new BsonDocument { { "bulkWrite", 1 }, { "errorsOnly", true }, { "ordered", true } });

            var options = new ClientBulkWriteOptions
            {
                BypassDocumentValidation = true,
                Comment = "note",
                IsOrdered = false,
                Let = new BsonDocument("v", 1),
                VerboseResult = true,
                WriteConcern = WriteConcern.WMajority
            };
            var full = new ClientBulkWriteOperation(models, options, settings, renderArgs);
            full.WriteConcern.Should().BeSameAs(WriteConcern.WMajority);
            CreateCommand(full, 5L).Should().Be(new BsonDocument
            {
                { "bulkWrite", 1 }, { "errorsOnly", false }, { "ordered", false }, { "bypassDocumentValidation", true }, { "comment", "note" },
                { "let", new BsonDocument("v", 1) }, { "writeConcern", new BsonDocument("w", "majority") }, { "txnNumber", 5L }
            });

            // E9: no cursor in the reply gives no individual-results cursor (the context is not touched on that path)
            var getIndividualResultsCursor = typeof(ClientBulkWriteOperation).GetMethod("GetIndividualResultsCursor", BindingFlags.NonPublic | BindingFlags.Instance);
            getIndividualResultsCursor.Invoke(operation, new object[] { operationContext, null, new BsonDocument("ok", 1) }).Should().BeNull();
        }

        [Fact]
        public void ClientBulkWriteOperation_has_no_partial_result_when_nothing_succeeded()
        {
            // E9: ToClientBulkWriteResult returns null when an ordered write failed on its first model or every model of an
            // unordered write failed; ToFinalResultsOrThrow then throws (there are write errors) with that null partial result
            var models = new BulkWriteModel[] { new BulkWriteInsertOneModel<BsonDocument>("d.c", new BsonDocument("_id", 1)) };
            var renderArgs = new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry);
            var rawResultType = Nested(typeof(ClientBulkWriteOperation), "BulkWriteRawResult");
            object CreateRawResult(bool withError)
            {
                var raw = Activator.CreateInstance(rawResultType, nonPublic: true);
                rawResultType.GetProperty("TopLevelException").GetValue(raw).Should().BeNull();
                if (withError)
                {
                    ((Dictionary<int, WriteError>)rawResultType.GetProperty("Errors").GetValue(raw)).Add(0, new WriteError(ServerErrorCategory.DuplicateKey, 11000, "dup", null));
                }

                return raw;
            }

            var toClientBulkWriteResult = typeof(ClientBulkWriteOperation).GetMethod("ToClientBulkWriteResult", BindingFlags.NonPublic | BindingFlags.Instance);
            var toFinalResultsOrThrow = typeof(ClientBulkWriteOperation).GetMethod("ToFinalResultsOrThrow", BindingFlags.NonPublic | BindingFlags.Instance);
            var connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
            foreach (var isOrdered in new[] { true, false })
            {
                var operation = new ClientBulkWriteOperation(models, new ClientBulkWriteOptions { IsOrdered = isOrdered }, new MessageEncoderSettings(), renderArgs);
                toClientBulkWriteResult.Invoke(operation, new[] { CreateRawResult(withError: true) }).Should().BeNull($"isOrdered {isOrdered}");
                var exception = Record.Exception(() => toFinalResultsOrThrow.Invoke(operation, new object[] { connectionId, CreateRawResult(withError: true) }));
                var clientBulkWriteException = exception.Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<ClientBulkWriteException>().Subject;
                clientBulkWriteException.PartialResult.Should().BeNull();
                clientBulkWriteException.WriteErrors.Keys.Should().Equal(0);

                var success = (ClientBulkWriteResult)toFinalResultsOrThrow.Invoke(operation, new object[] { connectionId, CreateRawResult(withError: false) });
                success.Acknowledged.Should().BeTrue();
                success.InsertResults.Should().BeEmpty();
            }
        }

        // ---- Task 8: collection, view, index and search-index admin operations ----

        // every type declared in the 13 Task 8 files (compiler-generated closures, local functions and async state machines are
        // skipped)
        private static Type[] Task8Types() => new[]
        {
            typeof(CompositeWriteOperation<>), typeof(CreateCollectionOperation), typeof(CreateViewOperation), typeof(CreateIndexRequest),
            typeof(CreateIndexesOperation), typeof(CreateSearchIndexRequest), typeof(CreateSearchIndexesOperation), typeof(UpdateSearchIndexOperation),
            typeof(DropCollectionOperation), typeof(DropDatabaseOperation), typeof(DropIndexOperation), typeof(DropSearchIndexOperation),
            typeof(RenameCollectionOperation)
        };

        // the 10 admin operations (each implements IWriteOperation<BsonDocument> and IRetryableWriteOperation<BsonDocument>)
        private static Type[] Task8Operations() => Task8Types().Where(t => t.Name.EndsWith("Operation")).ToArray();

        // the nullable reference positions: E1a, the optional settable members and their backing fields (unguarded setters, left
        // null by every constructor; the commands add them only when they are not null, and a null write concern is the server
        // default for WriteConcernHelper and the retryable write executor); E12, the search index request's name (null means
        // the server's default name; the request document omits it), the optional index request members, the encrypted fields
        // of the create/drop factories (null means a plain operation, no composite) and their internal copies, the create
        // operation's supported feature (only the encrypted-collection operations require one) and the composite's operation
        // name (the short constructor passes null); P3/R1, the configurator actions (invoked through ?.) and the encoder
        // settings that the create-collection, drop-collection, drop-database and rename constructors (and the drop factory)
        // do not guard and only forward into the T2 WriteCommandOperation(…, MessageEncoderSettings?). The create factory's
        // settings stay non-null (its encrypted branch forwards them into the guarded CreateIndexesOperation constructor), and
        // CreateIndexesOperation.WriteConcern is guarded (Task8_guarded_write_concern_setter_rejects_null)
        private static string[] Task8Nullable() => new[]
        {
            "CompositeWriteOperation`1.OperationName", "CompositeWriteOperation`1..ctor(operationName)",
            "CreateCollectionOperation.CreateEncryptedCreateCollectionOperationIfConfigured(encryptedFields)",
            "CreateCollectionOperation.CreateEncryptedCreateCollectionOperationIfConfigured(createCollectionOperationConfigurator)",
            "CreateCollectionOperation._changeStreamPreAndPostImages", "CreateCollectionOperation._clusteredIndex", "CreateCollectionOperation._collation",
            "CreateCollectionOperation._comment", "CreateCollectionOperation._encryptedFields", "CreateCollectionOperation._indexOptionDefaults",
            "CreateCollectionOperation._messageEncoderSettings", "CreateCollectionOperation._storageEngine", "CreateCollectionOperation._timeSeriesOptions",
            "CreateCollectionOperation._validator", "CreateCollectionOperation._writeConcern", "CreateCollectionOperation._supportedFeature",
            "CreateCollectionOperation.ChangeStreamPreAndPostImages", "CreateCollectionOperation.ClusteredIndex", "CreateCollectionOperation.Collation",
            "CreateCollectionOperation.Comment", "CreateCollectionOperation.EncryptedFields", "CreateCollectionOperation.IndexOptionDefaults",
            "CreateCollectionOperation.MessageEncoderSettings", "CreateCollectionOperation.StorageEngine", "CreateCollectionOperation.TimeSeriesOptions",
            "CreateCollectionOperation.Validator", "CreateCollectionOperation.WriteConcern",
            "CreateCollectionOperation..ctor(messageEncoderSettings)", "CreateCollectionOperation..ctor(supportedFeature)",
            "CreateViewOperation._collation", "CreateViewOperation._writeConcern", "CreateViewOperation.Collation", "CreateViewOperation.WriteConcern",
            "CreateIndexRequest.AdditionalOptions", "CreateIndexRequest.Collation", "CreateIndexRequest.DefaultLanguage", "CreateIndexRequest.LanguageOverride",
            "CreateIndexRequest.Name", "CreateIndexRequest.PartialFilterExpression", "CreateIndexRequest.StorageEngine", "CreateIndexRequest.Weights",
            "CreateIndexRequest.WildcardProjection",
            "CreateIndexesOperation._comment", "CreateIndexesOperation._commitQuorum", "CreateIndexesOperation.Comment", "CreateIndexesOperation.CommitQuorum",
            "CreateSearchIndexRequest.Name", "CreateSearchIndexRequest..ctor(name)",
            "CreateSearchIndexesOperation._writeConcern", "CreateSearchIndexesOperation.WriteConcern",
            "UpdateSearchIndexOperation._writeConcern", "UpdateSearchIndexOperation.WriteConcern",
            "DropCollectionOperation.CreateEncryptedDropCollectionOperationIfConfigured(encryptedFields)",
            "DropCollectionOperation.CreateEncryptedDropCollectionOperationIfConfigured(messageEncoderSettings)",
            "DropCollectionOperation.CreateEncryptedDropCollectionOperationIfConfigured(configureDropCollectionConfigurator)",
            "DropCollectionOperation._encryptedFields", "DropCollectionOperation._messageEncoderSettings", "DropCollectionOperation._writeConcern",
            "DropCollectionOperation.EncryptedFields", "DropCollectionOperation.MessageEncoderSettings", "DropCollectionOperation.WriteConcern",
            "DropCollectionOperation..ctor(messageEncoderSettings)",
            "DropDatabaseOperation._messageEncoderSettings", "DropDatabaseOperation._writeConcern", "DropDatabaseOperation.MessageEncoderSettings",
            "DropDatabaseOperation.WriteConcern", "DropDatabaseOperation..ctor(messageEncoderSettings)",
            "DropIndexOperation._comment", "DropIndexOperation._writeConcern", "DropIndexOperation.Comment", "DropIndexOperation.WriteConcern",
            "DropSearchIndexOperation._writeConcern", "DropSearchIndexOperation.WriteConcern",
            "RenameCollectionOperation._messageEncoderSettings", "RenameCollectionOperation._writeConcern", "RenameCollectionOperation.MessageEncoderSettings",
            "RenameCollectionOperation.WriteConcern", "RenameCollectionOperation..ctor(messageEncoderSettings)"
        };

        [Fact]
        public void Task8_reflection_sweep()
        {
            var nullable = Task8Nullable();
            nullable.Should().HaveCount(78).And.OnlyHaveUniqueItems(); // composite 2, create collection 27, view 4, index request 9, indexes 4, search request 2, search create/update 4, drop collection 10, drop database 5, drop index 4, drop search 2, rename 5

            var failures = new List<string>();
            var visited = SweepAll(Task8Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(430); // every reference position of the 13 types (independent of the annotations), counted by hand:
            // CompositeWriteOperation 10 (the operations field, 3 constructor parameters, OperationName, Execute 2 and ExecuteAsync 3
            // positions; the bare TResult result is skipped), CreateCollectionOperation 60 (13 fields, 13 properties, the factory's
            // 5 positions, the 2 constructors' 2 and 3 reference parameters, 24 method positions), CreateViewOperation 45 (7 fields,
            // 8 properties, 5 constructor parameters, 25 method positions), CreateIndexRequest 13 (10 properties, the keys parameter,
            // GetIndexName and CreateIndexDocument), CreateIndexesOperation 40, CreateSearchIndexRequest 5, CreateSearchIndexesOperation
            // 34, UpdateSearchIndexOperation 36, DropCollectionOperation 41, DropDatabaseOperation 33, DropIndexOperation 42 (two
            // constructors), DropSearchIndexOperation 35, RenameCollectionOperation 36 (the operation-name disposers are structs)
        }

        [Fact]
        public void Task8_pins()
        {
            // the admin operations' results are non-null (raw flag 1 on the type argument of each InterfaceImpl row, the
            // IExecutableInRetryableWriteContext<BsonDocument> row the compiler emits for the inherited interface included)
            Task8Operations().Should().HaveCount(10);
            foreach (var type in Task8Operations())
            {
                foreach (var @interface in new[] { typeof(IWriteOperation<>), typeof(IRetryableWriteOperation<>), typeof(IExecutableInRetryableWriteContext<>) })
                {
                    InterfaceImplNullableFlag(type, @interface, 1).Should().Be(1, $"{type.Name} : {@interface.Name}<BsonDocument>");
                }
            }

            // the composite returns its main operation's bare TResult (raw flag 1 on its InterfaceImpl row and its results)
            InterfaceImplNullableFlag(typeof(CompositeWriteOperation<>), typeof(IWriteOperation<>), 1).Should().Be(1, "CompositeWriteOperation<TResult> : IWriteOperation<TResult>");
            NullableFlag(Methods(typeof(CompositeWriteOperation<>), "Execute").Single().ReturnParameter, 0).Should().Be(1, "CompositeWriteOperation.Execute returns a bare TResult");
            NullableFlag(Methods(typeof(CompositeWriteOperation<>), "ExecuteAsync").Single().ReturnParameter, 1).Should().Be(1, "CompositeWriteOperation.ExecuteAsync returns Task<TResult> of a bare TResult");

            // the admin operations report a literal operation name
            foreach (var type in Task8Operations())
            {
                Property(type, "OperationName").ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.OperationName");
            }

            // the inputs: only the optional ones are nullable (the guarded namespaces, names, keys, pipelines, definitions and
            // requests stay non-null)
            var optional = new Dictionary<Type, string[]>
            {
                [typeof(CreateSearchIndexRequest)] = new[] { "name" },
                [typeof(DropCollectionOperation)] = new[] { "messageEncoderSettings" },
                [typeof(DropDatabaseOperation)] = new[] { "messageEncoderSettings" },
                [typeof(RenameCollectionOperation)] = new[] { "messageEncoderSettings" }
            };
            foreach (var type in Task8Types().Where(t => t != typeof(CompositeWriteOperation<>) && t != typeof(CreateCollectionOperation)))
            {
                foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    AssertParameters(constructor, optional.TryGetValue(type, out var names) ? names : Array.Empty<string>());
                }
            }

            foreach (var constructor in typeof(CreateCollectionOperation).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                AssertParameters(constructor, constructor.GetParameters().Length == 2 ? new[] { "messageEncoderSettings" } : new[] { "messageEncoderSettings", "supportedFeature" });
            }

            foreach (var constructor in typeof(CompositeWriteOperation<>).GetConstructors())
            {
                AssertParameters(constructor, constructor.GetParameters().Length == 1 ? Array.Empty<string>() : new[] { "operationName" });
            }

            AssertParameters(Methods(typeof(CreateCollectionOperation), "CreateEncryptedCreateCollectionOperationIfConfigured").Single(), "encryptedFields", "createCollectionOperationConfigurator");
            AssertParameters(Methods(typeof(DropCollectionOperation), "CreateEncryptedDropCollectionOperationIfConfigured").Single(), "encryptedFields", "messageEncoderSettings", "configureDropCollectionConfigurator");

            // no flow attribute anywhere in the 13 files
            foreach (var type in Task8Types())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)))
                {
                    foreach (var parameter in method.GetParameters().Concat(method is MethodInfo m ? new[] { m.ReturnParameter } : Array.Empty<ParameterInfo>()))
                    {
                        FlowAttributes(parameter).Should().BeEmpty($"{type.Name}.{method.Name} {parameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void Task8_guarded_write_concern_setter_rejects_null()
        {
            // E1b: CreateIndexesOperation.WriteConcern stays non-null (guard wins) with its WriteConcern.Acknowledged default
            var operation = new CreateIndexesOperation(new CollectionNamespace("d", "c"), new[] { new CreateIndexRequest(new BsonDocument("x", 1)) }, new MessageEncoderSettings());
            var info = Property(typeof(CreateIndexesOperation), "WriteConcern");
            info.ReadState.Should().Be(NullabilityState.NotNull);
            info.WriteState.Should().Be(NullabilityState.NotNull);
            operation.WriteConcern.Should().BeSameAs(WriteConcern.Acknowledged);
            Record.Exception(() => operation.WriteConcern = null).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            operation.WriteConcern = WriteConcern.WMajority;
            operation.WriteConcern.Should().BeSameAs(WriteConcern.WMajority);
        }

        [Fact]
        public void Task8_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Property(typeof(IWriteOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IRetryableWriteOperation<>), "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(IExecutableInRetryableWriteContext<>), "Execute").Single(), "context").ReadState.Should().Be(NullabilityState.NotNull);

            // the admin operations report a literal operation name (a legal narrowing of the interface's string?) and a nullable
            // write concern like the interface's, except CreateIndexesOperation, whose guarded write concern narrows it
            foreach (var type in Task8Operations())
            {
                AssertInterfaceParityWithNarrowedResults(type, typeof(IWriteOperation<BsonDocument>), "get_OperationName");
                AssertInterfaceParity(type, typeof(IExecutableInRetryableWriteContext<BsonDocument>));
                if (type == typeof(CreateIndexesOperation))
                {
                    AssertInterfaceParityWithNarrowedResults(type, typeof(IRetryableWriteOperation<BsonDocument>), "get_WriteConcern");
                }
                else
                {
                    AssertInterfaceParity(type, typeof(IRetryableWriteOperation<BsonDocument>));
                    Property(type, "WriteConcern").ReadState.Should().Be(NullabilityState.Nullable, $"{type.Name}.WriteConcern");
                }
            }

            // the composite's operation name is nullable like the interface's (the short constructor passes null)
            AssertInterfaceParity(typeof(CompositeWriteOperation<BsonDocument>), typeof(IWriteOperation<BsonDocument>));
            Property(typeof(CompositeWriteOperation<>), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Task8_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(CompositeWriteOperation<>)).Should().Be(1); // Execute (binding)
            foreach (var type in Task8Operations())
            {
                AssertAsyncTwinParity(type).Should().Be(3, type.Name); // Execute (binding), Execute (context), ExecuteAttempt
            }

            AssertAsyncTwinParity(typeof(CreateIndexRequest)).Should().Be(0);
            AssertAsyncTwinParity(typeof(CreateSearchIndexRequest)).Should().Be(0);
        }

        [Fact]
        public void Search_index_requests_and_operations_omit_a_null_name_and_type_from_their_commands()
        {
            // E12: a null name means the server's default index name, and a null type the default "search" type; neither is sent
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();
            var definition = new BsonDocument("mappings", new BsonDocument("dynamic", true));

            var request = new CreateSearchIndexRequest(null, null, new BsonDocument());
            request.Name.Should().BeNull();
            request.CreateIndexDocument().Should().Be(new BsonDocument("definition", new BsonDocument()));
            new CreateSearchIndexRequest("i", SearchIndexType.VectorSearch, definition).CreateIndexDocument()
                .Should().Be(new BsonDocument { { "name", "i" }, { "type", "vectorSearch" }, { "definition", definition } });
            new CreateSearchIndexRequest(null, SearchIndexType.Search, definition).CreateIndexDocument()
                .Should().Be(new BsonDocument { { "type", "search" }, { "definition", definition } });
            Record.Exception(() => new CreateSearchIndexRequest("i", null, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("definition");

            var create = new CreateSearchIndexesOperation(collectionNamespace, new[] { request }, settings);
            create.WriteConcern.Should().BeNull();
            create.CreateCommand(operationContext, connectionDescription, null)
                .Should().Be(new BsonDocument { { "createSearchIndexes", "c" }, { "indexes", new BsonArray { new BsonDocument("definition", new BsonDocument()) } } });

            var update = new UpdateSearchIndexOperation(collectionNamespace, "i", definition, settings);
            update.WriteConcern.Should().BeNull();
            update.CreateCommand(operationContext, connectionDescription, null)
                .Should().Be(new BsonDocument { { "updateSearchIndex", "c" }, { "name", "i" }, { "definition", definition } });

            var drop = new DropSearchIndexOperation(collectionNamespace, "i", settings);
            drop.WriteConcern.Should().BeNull();
            drop.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument { { "dropSearchIndex", "c" }, { "name", "i" } });
        }

        [Fact]
        public void CreateIndexRequest_starts_without_its_optional_members_and_renders_only_the_key_and_the_default_name()
        {
            // E12: the optional members start null and are rendered only when set (the E13 factories); the name falls back to
            // the additional options' name, then to the name derived from the keys
            var keys = new BsonDocument { { "x", 1 }, { "y", -1 } };
            var request = new CreateIndexRequest(keys);
            new object[]
            {
                request.AdditionalOptions, request.Collation, request.DefaultLanguage, request.LanguageOverride, request.Name, request.PartialFilterExpression,
                request.StorageEngine, request.Weights, request.WildcardProjection
            }.Should().OnlyContain(x => x == null);
            request.GetIndexName().Should().Be("x_1_y_-1");
            request.CreateIndexDocument().Should().Be(new BsonDocument { { "key", keys }, { "name", "x_1_y_-1" } });
            new CreateIndexRequest(keys) { AdditionalOptions = new BsonDocument { { "name", "fromOptions" }, { "extra", true } } }.CreateIndexDocument()
                .Should().Be(new BsonDocument { { "key", keys }, { "name", "fromOptions" }, { "extra", true } });
            new CreateIndexRequest(keys) { Name = "n", AdditionalOptions = new BsonDocument("name", "ignored") }.GetIndexName().Should().Be("n");
            Record.Exception(() => new CreateIndexRequest(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("keys");

            var full = new CreateIndexRequest(keys)
            {
                Name = "n",
                Background = true,
                Bits = 26,
                Collation = new Collation("en"),
                DefaultLanguage = "fr",
                ExpireAfter = TimeSpan.FromSeconds(3),
                Hidden = false,
                LanguageOverride = "lang",
                Max = 10,
                Min = -10,
                PartialFilterExpression = new BsonDocument("a", 1),
                Sparse = true,
                SphereIndexVersion = 3,
                StorageEngine = new BsonDocument("wiredTiger", new BsonDocument()),
                TextIndexVersion = 3,
                Unique = true,
                Version = 2,
                Weights = new BsonDocument("t", 5),
                WildcardProjection = new BsonDocument("w", 1)
            };
            full.CreateIndexDocument().Should().Be(new BsonDocument
            {
                { "key", keys }, { "name", "n" }, { "background", true }, { "bits", 26 }, { "collation", new BsonDocument("locale", "en") },
                { "default_language", "fr" }, { "expireAfterSeconds", 3.0 }, { "hidden", false }, { "language_override", "lang" }, { "max", 10.0 },
                { "min", -10.0 }, { "partialFilterExpression", new BsonDocument("a", 1) }, { "sparse", true }, { "2dsphereIndexVersion", 3 },
                { "storageEngine", new BsonDocument("wiredTiger", new BsonDocument()) }, { "textIndexVersion", 3 }, { "unique", true }, { "v", 2 },
                { "weights", new BsonDocument("t", 5) }, { "wildcardProjection", new BsonDocument("w", 1) }
            });
        }

        [Fact]
        public void CreateIndexesOperation_starts_without_its_optional_members_and_omits_them_from_its_command()
        {
            // E1a: the comment and commit quorum start null and are sent only when set; the guarded write concern defaults to
            // Acknowledged, the server default, which sends no writeConcern
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var operation = new CreateIndexesOperation(new CollectionNamespace("d", "c"), new[] { new CreateIndexRequest(new BsonDocument("x", 1)) }, new MessageEncoderSettings());
            operation.Comment.Should().BeNull();
            operation.CommitQuorum.Should().BeNull();
            operation.MaxTime.Should().NotHaveValue();
            var index = new BsonDocument { { "key", new BsonDocument("x", 1) }, { "name", "x_1" } };
            operation.CreateCommand(operationContext, connectionDescription, null)
                .Should().Be(new BsonDocument { { "createIndexes", "c" }, { "indexes", new BsonArray { index } } });

            operation.Comment = "note";
            operation.CommitQuorum = CreateIndexCommitQuorum.Majority;
            operation.MaxTime = TimeSpan.FromSeconds(2);
            operation.WriteConcern = WriteConcern.WMajority;
            operation.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument
            {
                { "createIndexes", "c" }, { "indexes", new BsonArray { index } }, { "maxTimeMS", 2000 }, { "writeConcern", new BsonDocument("w", "majority") },
                { "comment", "note" }, { "commitQuorum", "majority" }
            });
        }

        [Fact]
        public void Create_collection_and_view_operations_start_without_their_optional_members_and_omit_them_from_their_commands()
        {
            // E1a/E12: the create-collection factory returns a plain operation without encrypted fields (a null configurator is
            // tolerated), and a composite (whose operation name is the main operation's) with them; R1: the constructor accepts
            // null encoder settings
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();

            var plain = CreateCollectionOperation.CreateEncryptedCreateCollectionOperationIfConfigured(collectionNamespace, null, settings, null);
            var operation = plain.Should().BeOfType<CreateCollectionOperation>().Subject;
            new object[]
            {
                operation.ChangeStreamPreAndPostImages, operation.ClusteredIndex, operation.Collation, operation.Comment, operation.EncryptedFields,
                operation.IndexOptionDefaults, operation.StorageEngine, operation.TimeSeriesOptions, operation.Validator, operation.WriteConcern
            }.Should().OnlyContain(x => x == null);
            operation.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument("create", "c"));
            new CreateCollectionOperation(collectionNamespace, null).MessageEncoderSettings.Should().BeNull();

            var configured = (CreateCollectionOperation)CreateCollectionOperation.CreateEncryptedCreateCollectionOperationIfConfigured(collectionNamespace, null, settings, o =>
            {
                o.Capped = true;
                o.MaxSize = 4096;
                o.MaxDocuments = 10;
                o.ValidationAction = DocumentValidationAction.Warn;
                o.ValidationLevel = DocumentValidationLevel.Moderate;
                o.Collation = new Collation("en");
                o.ExpireAfter = TimeSpan.FromSeconds(60);
                o.TimeSeriesOptions = new TimeSeriesOptions("t");
            });
            configured.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument
            {
                { "create", "c" }, { "capped", true }, { "size", 4096L }, { "max", 10L }, { "validationAction", "warn" }, { "validationLevel", "moderate" },
                { "collation", new BsonDocument("locale", "en") }, { "expireAfterSeconds", 60.0 }, { "timeseries", new BsonDocument("timeField", "t") }
            });

            var encrypted = CreateCollectionOperation.CreateEncryptedCreateCollectionOperationIfConfigured(collectionNamespace, new BsonDocument("fields", new BsonArray()), settings, null);
            encrypted.Should().BeOfType<CompositeWriteOperation<BsonDocument>>().Which.OperationName.Should().Be("createCollection");

            // the view operation's collation and write concern start null and are sent only when set
            var view = new CreateViewOperation(new DatabaseNamespace("d"), "v", "c", Array.Empty<BsonDocument>(), settings);
            view.Collation.Should().BeNull();
            view.WriteConcern.Should().BeNull();
            view.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument { { "create", "v" }, { "viewOn", "c" }, { "pipeline", new BsonArray() } });
            view.Collation = new Collation("en");
            view.CreateCommand(operationContext, connectionDescription, null)["collation"].Should().Be(new BsonDocument("locale", "en"));
        }

        [Fact]
        public void Drop_and_rename_operations_start_without_their_optional_members_and_omit_them_from_their_commands()
        {
            // E1a/E12: the drop-collection factory returns a plain operation without encrypted fields (a null configurator is
            // tolerated), and a composite with them; R1: the drop-collection, drop-database and rename constructors accept null
            // encoder settings; the optional members start null and are sent only when set
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var connectionDescription = CreateConnectionDescription(supportsSessions: false);
            var collectionNamespace = new CollectionNamespace("d", "c");
            var settings = new MessageEncoderSettings();

            var dropCollection = DropCollectionOperation.CreateEncryptedDropCollectionOperationIfConfigured(collectionNamespace, null, null, null)
                .Should().BeOfType<DropCollectionOperation>().Subject;
            dropCollection.EncryptedFields.Should().BeNull();
            dropCollection.WriteConcern.Should().BeNull();
            dropCollection.MessageEncoderSettings.Should().BeNull();
            dropCollection.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument("drop", "c"));
            new DropCollectionOperation(collectionNamespace, settings).WriteConcern.Should().BeNull();
            DropCollectionOperation.CreateEncryptedDropCollectionOperationIfConfigured(collectionNamespace, new BsonDocument("fields", new BsonArray()), settings, null)
                .Should().BeOfType<CompositeWriteOperation<BsonDocument>>().Which.OperationName.Should().Be("dropCollection");

            var dropDatabase = new DropDatabaseOperation(new DatabaseNamespace("d"), null);
            dropDatabase.WriteConcern.Should().BeNull();
            dropDatabase.MessageEncoderSettings.Should().BeNull();
            dropDatabase.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument("dropDatabase", 1));

            var dropIndex = new DropIndexOperation(collectionNamespace, new BsonDocument("x", 1), settings);
            dropIndex.Comment.Should().BeNull();
            dropIndex.WriteConcern.Should().BeNull();
            dropIndex.IndexName.Should().Be("x_1");
            dropIndex.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument { { "dropIndexes", "c" }, { "index", "x_1" } });
            dropIndex.MaxTime = TimeSpan.FromSeconds(1);
            dropIndex.Comment = "note";
            dropIndex.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument { { "dropIndexes", "c" }, { "index", "x_1" }, { "maxTimeMS", 1000 }, { "comment", "note" } });

            var rename = new RenameCollectionOperation(collectionNamespace, new CollectionNamespace("d", "c2"), null);
            rename.WriteConcern.Should().BeNull();
            rename.MessageEncoderSettings.Should().BeNull();
            rename.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument { { "renameCollection", "d.c" }, { "to", "d.c2" } });
            rename.DropTarget = true;
            rename.WriteConcern = WriteConcern.WMajority;
            rename.CreateCommand(operationContext, connectionDescription, null).Should().Be(new BsonDocument
            {
                { "renameCollection", "d.c" }, { "to", "d.c2" }, { "dropTarget", true }, { "writeConcern", new BsonDocument("w", "majority") }
            });
        }

        [Fact]
        public void Drop_operations_ignore_only_namespace_not_found_errors_and_read_their_code_from_the_reply()
        {
            // E12: the drop operations' catch returns ex.Result only after ShouldIgnoreException matched it, and the match reads
            // ex.Code, which dereferences the reply document: an exception without a reply throws before Result is read
            var connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
            var notFound = new MongoCommandException(connectionId, "ns not found", new BsonDocument("drop", "c"), new BsonDocument { { "ok", 0 }, { "code", 26 }, { "errmsg", "ns not found" } });
            var other = new MongoCommandException(connectionId, "boom", new BsonDocument("drop", "c"), new BsonDocument { { "ok", 0 }, { "code", 2 }, { "errmsg", "boom" } });
            var withoutReply = new MongoCommandException(connectionId, "no reply", new BsonDocument("drop", "c"));
            var settings = new MessageEncoderSettings();
            var collectionNamespace = new CollectionNamespace("d", "c");
            foreach (var operation in new object[] { new DropCollectionOperation(collectionNamespace, settings), new DropIndexOperation(collectionNamespace, "x_1", settings), new DropSearchIndexOperation(collectionNamespace, "i", settings) })
            {
                var shouldIgnoreException = operation.GetType().GetMethod("ShouldIgnoreException", BindingFlags.NonPublic | BindingFlags.Instance);
                ((bool)shouldIgnoreException.Invoke(operation, new object[] { notFound })).Should().BeTrue(operation.GetType().Name);
                ((bool)shouldIgnoreException.Invoke(operation, new object[] { other })).Should().BeFalse(operation.GetType().Name);
                Record.Exception(() => shouldIgnoreException.Invoke(operation, new object[] { withoutReply }))
                    .Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<NullReferenceException>(operation.GetType().Name);
            }
        }

        [Fact]
        public void CompositeWriteOperation_returns_its_main_operations_result()
        {
            // E12: the short constructor leaves the operation name null; the constructor requires exactly one main operation, and
            // Execute/ExecuteAsync run every operation in order and return the main one's result
            using var session = NoCoreSession.NewHandle();
            using var operationContext = new OperationContext(session);
            var binding = new Mock<IWriteBinding>().Object;
            var calls = new List<string>();
            IWriteOperation<BsonDocument> Operation(string name)
            {
                var mock = new Mock<IWriteOperation<BsonDocument>>();
                mock.Setup(o => o.Execute(operationContext, binding)).Returns(() => { calls.Add(name); return new BsonDocument("from", name); });
                mock.Setup(o => o.ExecuteAsync(operationContext, binding)).Returns(() => { calls.Add(name + "Async"); return Task.FromResult(new BsonDocument("from", name)); });
                return mock.Object;
            }

            var composite = new CompositeWriteOperation<BsonDocument>((Operation("a"), false), (Operation("main"), true), (Operation("b"), false));
            composite.OperationName.Should().BeNull();
            composite.Execute(operationContext, binding).Should().Be(new BsonDocument("from", "main"));
            composite.ExecuteAsync(operationContext, binding).GetAwaiter().GetResult().Should().Be(new BsonDocument("from", "main"));
            calls.Should().Equal("a", "main", "b", "aAsync", "mainAsync", "bAsync");
            new CompositeWriteOperation<BsonDocument>("named", (Operation("main"), true)).OperationName.Should().Be("named");

            Record.Exception(() => new CompositeWriteOperation<BsonDocument>((Operation("a"), false))).Should().BeOfType<ArgumentException>();
            Record.Exception(() => new CompositeWriteOperation<BsonDocument>((Operation("a"), true), (Operation("b"), true))).Should().BeOfType<ArgumentException>();
            Record.Exception(() => new CompositeWriteOperation<BsonDocument>()).Should().BeOfType<ArgumentOutOfRangeException>();
        }
    }
}
#endif
