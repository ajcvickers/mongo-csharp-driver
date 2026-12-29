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
using MongoDB.Driver.Authentication;
using MongoDB.Driver.Authentication.Plain;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests.Authentication
{
    // Contract tests for the nullable rollout of the Driver's internal Authentication types (Pass 2f): annotations that
    // encode a deliberate decision must be visible through reflection. Every type here is internal (reached through the
    // test project's InternalsVisibleTo, or through BindingFlags.NonPublic for private members). These tests never connect
    // to a server, never open a socket, never call native code, never read real environment variables or files, register
    // nothing globally (they only read the default MongoClientSettings.Extensions.SaslMechanisms registry), and use only
    // obviously fake credentials.
    public class NullableInternalAuthenticationContractTests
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
        // reports Unknown or Nullable whether or not '?' was written (copied from NullableInternalOperationsContractTests.cs).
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

        // F20: every method Foo declared by the type that has a FooAsync twin (the same parameter types, either all of them or
        // all but a trailing CancellationToken of the twin; compared by name, so the twins of generic methods match although
        // each declares its own type parameters) is annotated identically: the parameters carry the same nullability, and the
        // Task<T> or ValueTask<T> element of FooAsync carries Foo's return nullability, including the element states of a
        // value-tuple result such as the SASL steps' (byte[]? BytesToSendToServer, ISaslStep? NextStep) (the raw flag for a
        // bare type parameter, whose NullabilityInfo state is TFM-variable). Returns the number of twin pairs compared.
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
                var syncMethod = methods.SingleOrDefault(m => m.Name == syncName && SameTypes(m.GetParameters(), withoutToken))
                    ?? methods.SingleOrDefault(m => m.Name == syncName && SameTypes(m.GetParameters(), allAsyncParameters));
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
        // NullableAttribute (copied from NullableInternalOperationsContractTests.cs).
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

        private static OperationContext CreateOperationContext() => new OperationContext(NoCoreSession.NewHandle());

        private static ConnectionDescription CreateConnectionDescription(BsonDocument hello = null, bool initialized = false)
        {
            var serverId = new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017));
            var connectionId = initialized ? new ConnectionId(serverId).WithServerValue(1) : new ConnectionId(serverId);
            return new ConnectionDescription(connectionId, new HelloResult(hello ?? new BsonDocument { { "ok", 1 }, { "maxWireVersion", WireVersion.Server70 } }));
        }

        // ---- Task 1: the root authenticator framework and helpers ----

        // every type declared in the 11 Task 1 files (none declares a nested type; compiler-generated closures are skipped)
        private static Type[] Task1Types() => new[]
        {
            typeof(IAuthenticator), typeof(IAuthenticatorFactory), typeof(AuthenticatorFactory), typeof(AuthenticationHelper),
            typeof(UsernamePasswordCredential), typeof(SaslPrepHelper), typeof(SaslMapParser), typeof(SaslAuthenticator),
            typeof(SaslMechanismRegistry), typeof(DefaultAuthenticator), typeof(MongoDBX509Authenticator)
        };

        // the nullable reference positions: F6, AuthenticationHelper returns early without an authenticator (the 2c
        // ConnectionInitializerContext.Authenticator is null without a credential); F5, SaslAuthenticator.TryCreate stores
        // the evidence (null without a password), the mechanism properties (null from DefaultAuthenticator) and the server
        // API (null without a Stable API) into the all-nullable 1g SaslContext or the wire protocol, its Try* out, the
        // speculative step (null until CustomizeInitialHelloCommand, and for every mechanism that does not speculate) and
        // the speculative reply and step of TryUseSpeculativeAuthentication; F4, the registry's Try* out; F7,
        // DefaultAuthenticator's evidence, server API and the speculative authenticator (null until
        // CustomizeInitialHelloCommand); F8, the X.509 username (optional: the server uses the certificate subject) and
        // server API
        private static string[] Task1Nullable() => new[]
        {
            "AuthenticationHelper.Authenticate(authenticator)", "AuthenticationHelper.AuthenticateAsync(authenticator)",
            "SaslAuthenticator.TryCreate(identityEvidence)", "SaslAuthenticator.TryCreate(mechanismProperties)",
            "SaslAuthenticator.TryCreate(serverApi)", "SaslAuthenticator.TryCreate(authenticator)",
            "SaslAuthenticator..ctor(serverApi)", "SaslAuthenticator._serverApi", "SaslAuthenticator._speculativeContinueStep",
            "SaslAuthenticator.TryUseSpeculativeAuthentication(result)", "SaslAuthenticator.TryUseSpeculativeAuthentication(step)",
            "SaslMechanismRegistry.TryCreate(mechanism)",
            "DefaultAuthenticator..ctor(identityEvidence)", "DefaultAuthenticator..ctor(serverApi)",
            "DefaultAuthenticator._identityEvidence", "DefaultAuthenticator._serverApi", "DefaultAuthenticator._speculativeAuthenticator",
            "MongoDBX509Authenticator..ctor(username)", "MongoDBX509Authenticator..ctor(serverApi)",
            "MongoDBX509Authenticator._username", "MongoDBX509Authenticator._serverApi"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var nullable = Task1Nullable();
            nullable.Should().HaveCount(21).And.OnlyHaveUniqueItems(); // F6 2 + F5 9 + F4 1 + F7 5 + F8 4

            var failures = new List<string>();
            var visited = SweepAll(Task1Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(154); // every reference position of the 11 types (independent of the annotations), counted by hand:
            // IAuthenticator 11, IAuthenticatorFactory 1, AuthenticatorFactory 3, AuthenticationHelper 18 (the three
            // MongoPasswordDigest overloads 9), UsernamePasswordCredential 15, SaslPrepHelper 6, SaslMapParser 7,
            // SaslAuthenticator 38 (2 const fields), SaslMechanismRegistry 6, DefaultAuthenticator 28, MongoDBX509Authenticator 21
        }

        [Fact]
        public void Task1_pins()
        {
            // F19: the three [NotNullWhen(true)] of Task 1, and no other flow attribute in the 11 files
            FlowAttributes(Methods(typeof(SaslMechanismRegistry), "TryCreate").Single().GetParameters().Single(p => p.Name == "mechanism")).Should().Equal("NotNullWhenAttribute(True)");
            FlowAttributes(Methods(typeof(SaslAuthenticator), "TryCreate").Single().GetParameters().Single(p => p.Name == "authenticator")).Should().Equal("NotNullWhenAttribute(True)");
            var tryUseSpeculativeAuthentication = Methods(typeof(SaslAuthenticator), "TryUseSpeculativeAuthentication").Single();
            FlowAttributes(tryUseSpeculativeAuthentication.GetParameters().Single(p => p.Name == "result")).Should().Equal("NotNullWhenAttribute(True)");
            FlowAttributes(tryUseSpeculativeAuthentication.GetParameters().Single(p => p.Name == "step")).Should().BeEmpty("the continue step can be null although the reply is used");
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var flowAttributeCount = Task1Types()
                .SelectMany(t => t.GetMethods(flags).Cast<MethodBase>().Concat(t.GetConstructors(flags)))
                .SelectMany(m => m.GetParameters().Concat(m is MethodInfo mi ? new[] { mi.ReturnParameter } : Array.Empty<ParameterInfo>()))
                .Sum(p => FlowAttributes(p).Length);
            flowAttributeCount.Should().Be(3);

            // F5/F7/F8: the guarded or creator-evidenced inputs stay non-null
            AssertParameters(Methods(typeof(SaslAuthenticator), "TryCreate").Single(), "identityEvidence", "mechanismProperties", "serverApi", "authenticator");
            AssertParameters(typeof(SaslAuthenticator).GetConstructors(flags).Single(), "serverApi");
            AssertParameters(typeof(DefaultAuthenticator).GetConstructors(flags).Single(), "identityEvidence", "serverApi");
            AssertParameters(typeof(MongoDBX509Authenticator).GetConstructors(flags).Single(), "username", "serverApi");
            AssertParameters(Methods(typeof(SaslMechanismRegistry), "Register").Single());
            AssertParameters(typeof(AuthenticatorFactory).GetConstructors(flags).Single());
            Return(Methods(typeof(IAuthenticatorFactory), "Create").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // F6: MongoPasswordDigest stays non-null (its only caller, ScramSha1Algorithm.Hi, passes the guarded credential)
            foreach (var method in Methods(typeof(AuthenticationHelper), "MongoPasswordDigest"))
            {
                AssertParameters(method);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            }

            // F9: the root helpers are non-null in and out
            Property(typeof(UsernamePasswordCredential), "Username").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(UsernamePasswordCredential), "SaslPreppedPassword").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(SaslPrepHelper), "SaslPrepStored").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            var parse = Methods(typeof(SaslMapParser), "Parse").Single();
            Return(parse).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(parse)).Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull);
        }

        [Fact]
        public void Task1_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Property(typeof(IAuthenticator), "Name").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IAuthenticator), "CustomizeInitialHelloCommand").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(IAuthenticator), "Authenticate").Single(), "description").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IAuthenticatorFactory), "Create").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            var registryTryCreate = Methods(typeof(ISaslMechanismRegistry), "TryCreate").Single();
            Param(registryTryCreate, "mechanism").ReadState.Should().Be(NullabilityState.Nullable);
            FlowAttributes(registryTryCreate.GetParameters().Single(p => p.Name == "mechanism")).Should().Equal("NotNullWhenAttribute(True)");

            AssertInterfaceParity(typeof(SaslMechanismRegistry), typeof(ISaslMechanismRegistry));
            AssertInterfaceParity(typeof(SaslAuthenticator), typeof(IAuthenticator));
            AssertInterfaceParity(typeof(DefaultAuthenticator), typeof(IAuthenticator));
            AssertInterfaceParity(typeof(MongoDBX509Authenticator), typeof(IAuthenticator));
            AssertInterfaceParity(typeof(AuthenticatorFactory), typeof(IAuthenticatorFactory));
        }

        [Fact]
        public void Task1_async_twin_parity()
        {
            AssertAsyncTwinParity(typeof(IAuthenticator)).Should().Be(1);
            AssertAsyncTwinParity(typeof(SaslAuthenticator)).Should().Be(1);
            AssertAsyncTwinParity(typeof(DefaultAuthenticator)).Should().Be(1);
            AssertAsyncTwinParity(typeof(MongoDBX509Authenticator)).Should().Be(1);
            AssertAsyncTwinParity(typeof(AuthenticationHelper)).Should().Be(1);

            // the helper's tuple-element and same-parameter-list (trailing CancellationToken on both twins) matching, on the
            // annotated 1g ISaslStep: Execute(SaslConversation?, byte[]?, CancellationToken) returns
            // (byte[]? BytesToSendToServer, ISaslStep? NextStep) and ExecuteAsync returns a Task of the same tuple
            AssertAsyncTwinParity(typeof(ISaslStep)).Should().Be(1);
            GenericArgumentStates(Return(Methods(typeof(ISaslStep), "Execute").Single())).Should().Equal(NullabilityState.Nullable, NullabilityState.Nullable);
        }

        [Fact]
        public void AuthenticationHelper_returns_without_an_authenticator_and_skips_arbiters()
        {
            using var operationContext = CreateOperationContext();
            var description = CreateConnectionDescription();
            var connection = new Mock<IConnection>(MockBehavior.Strict);

            AuthenticationHelper.Authenticate(operationContext, connection.Object, description, null);
            AuthenticationHelper.AuthenticateAsync(operationContext, connection.Object, description, null).GetAwaiter().GetResult();
            connection.VerifyNoOtherCalls();

            var arbiter = CreateConnectionDescription(new BsonDocument { { "ok", 1 }, { "setName", "rs" }, { "arbiterOnly", true }, { "maxWireVersion", WireVersion.Server70 } });
            var authenticator = new Mock<IAuthenticator>(MockBehavior.Strict);
            AuthenticationHelper.Authenticate(operationContext, connection.Object, arbiter, authenticator.Object);
            AuthenticationHelper.AuthenticateAsync(operationContext, connection.Object, arbiter, authenticator.Object).GetAwaiter().GetResult();
            authenticator.VerifyNoOtherCalls();

            authenticator.Setup(a => a.Authenticate(operationContext, connection.Object, description));
            authenticator.Setup(a => a.AuthenticateAsync(operationContext, connection.Object, description)).Returns(Task.CompletedTask);
            AuthenticationHelper.Authenticate(operationContext, connection.Object, description, authenticator.Object);
            AuthenticationHelper.AuthenticateAsync(operationContext, connection.Object, description, authenticator.Object).GetAwaiter().GetResult();
            authenticator.Verify(a => a.Authenticate(operationContext, connection.Object, description), Times.Once);
            authenticator.Verify(a => a.AuthenticateAsync(operationContext, connection.Object, description), Times.Once);
            connection.VerifyNoOtherCalls();
        }

        [Fact]
        public void SaslMechanismRegistry_TryCreate_returns_null_for_an_unregistered_mechanism_and_throws_for_a_null_name()
        {
            var registry = new SaslMechanismRegistry();
            registry.TryCreate(new SaslContext { Mechanism = "X" }, out var mechanism).Should().BeFalse();
            mechanism.Should().BeNull();

            // F4 hybrid: a SaslContext without a Mechanism throws ArgumentNullException from ConcurrentDictionary, as before
            var exception = Record.Exception(() => registry.TryCreate(new SaslContext(), out _));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("key");

            var defaultRegistry = SaslMechanismRegistry.CreateDefaultInstance();
            var context = new SaslContext { Mechanism = "PLAIN", Identity = new MongoExternalIdentity("$external", "u"), IdentityEvidence = new PasswordEvidence("fake") };
            defaultRegistry.TryCreate(context, out var plain).Should().BeTrue();
            plain.Should().BeOfType<PlainSaslMechanism>();
        }

        [Fact]
        public void SaslAuthenticator_TryCreate_returns_null_for_an_unknown_mechanism_and_accepts_null_optional_inputs()
        {
            var endPoints = new EndPoint[] { new DnsEndPoint("localhost", 27017) };
            var identity = new MongoExternalIdentity("$external", "u");

            SaslAuthenticator.TryCreate("UNKNOWN", endPoints, identity, null, null, null, out var unknown).Should().BeFalse();
            unknown.Should().BeNull();

            SaslAuthenticator.TryCreate("PLAIN", endPoints, identity, new PasswordEvidence("fake"), null, null, out var authenticator).Should().BeTrue();
            authenticator.Should().BeOfType<SaslAuthenticator>().Which.Mechanism.Should().BeOfType<PlainSaslMechanism>();
        }

        [Fact]
        public void SaslAuthenticator_CustomizeInitialHelloCommand_adds_the_speculative_start_only_for_a_speculative_step()
        {
            using var operationContext = CreateOperationContext();

            // F5: a mechanism that does not speculate leaves the hello unchanged and the continue step null
            var nonSpeculative = new Mock<ISaslMechanism>();
            nonSpeculative.Setup(m => m.CreateSpeculativeAuthenticationStep()).Returns((ISaslStep)null);
            var hello = new BsonDocument("hello", 1);
            var authenticator = new SaslAuthenticator(nonSpeculative.Object, serverApi: null);
            authenticator.CustomizeInitialHelloCommand(operationContext, hello).Should().BeSameAs(hello);
            hello.Should().Be(new BsonDocument("hello", 1));
            typeof(SaslAuthenticator).GetField("_speculativeContinueStep", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(authenticator).Should().BeNull();

            // a speculative step's bytes become the saslStart payload, with the mechanism's database
            var step = new Mock<ISaslStep>();
            step.Setup(s => s.Execute(null, null, It.IsAny<CancellationToken>())).Returns((new byte[] { 1, 2 }, (ISaslStep)null));
            var speculative = new Mock<ISaslMechanism>();
            speculative.SetupGet(m => m.Name).Returns("M");
            speculative.SetupGet(m => m.DatabaseName).Returns("db");
            speculative.Setup(m => m.CreateSpeculativeAuthenticationStep()).Returns(step.Object);
            hello = new BsonDocument("hello", 1);
            new SaslAuthenticator(speculative.Object, serverApi: null).CustomizeInitialHelloCommand(operationContext, hello);
            hello.Should().Be(new BsonDocument
            {
                { "hello", 1 },
                { "speculativeAuthenticate", new BsonDocument { { "saslStart", 1 }, { "mechanism", "M" }, { "payload", new BsonBinaryData(new byte[] { 1, 2 }) }, { "db", "db" } } }
            });

            // F5 hybrid: a speculative step returning null bytes throws ArgumentNullException from BsonDocument.Add, as before
            var nullBytesStep = new Mock<ISaslStep>();
            nullBytesStep.Setup(s => s.Execute(null, null, It.IsAny<CancellationToken>())).Returns(((byte[])null, (ISaslStep)null));
            speculative.Setup(m => m.CreateSpeculativeAuthenticationStep()).Returns(nullBytesStep.Object);
            var exception = Record.Exception(() => new SaslAuthenticator(speculative.Object, serverApi: null).CustomizeInitialHelloCommand(operationContext, new BsonDocument("hello", 1)));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
        }

        [Fact]
        public void SaslAuthenticator_TryUseSpeculativeAuthentication_uses_the_reply_only_before_the_connection_is_initialized()
        {
            var method = Methods(typeof(SaslAuthenticator), "TryUseSpeculativeAuthentication").Single();
            var authenticator = new SaslAuthenticator(new Mock<ISaslMechanism>().Object, serverApi: null);
            var speculativeReply = new BsonDocument { { "conversationId", 1 }, { "done", false }, { "payload", new BsonBinaryData(new byte[] { 1 }) } };
            var hello = new BsonDocument { { "ok", 1 }, { "maxWireVersion", WireVersion.Server70 }, { "speculativeAuthenticate", speculativeReply } };

            object[] Invoke(ConnectionDescription description)
            {
                var arguments = new object[] { description, null, null };
                var used = (bool)method.Invoke(authenticator, arguments);
                return new[] { used, arguments[1], arguments[2] };
            }

            // true with the reply and a null continue step (CustomizeInitialHelloCommand never ran: the step is null on the true path)
            Invoke(CreateConnectionDescription(hello)).Should().Equal(true, speculativeReply, null);
            Invoke(CreateConnectionDescription(hello, initialized: true)).Should().Equal(false, null, null);
            Invoke(CreateConnectionDescription()).Should().Equal(false, null, null);
        }

        [Fact]
        public void DefaultAuthenticator_speculates_with_SCRAM_SHA_256_and_reuses_that_authenticator_only_for_a_speculative_reply()
        {
            using var operationContext = CreateOperationContext();
            var endPoints = new EndPoint[] { new DnsEndPoint("localhost", 27017) };
            var identity = new MongoInternalIdentity("admin", "u");
            var authenticator = new DefaultAuthenticator(identity, new PasswordEvidence("fake"), endPoints, serverApi: null);
            var getOrCreate = Methods(typeof(DefaultAuthenticator), "GetOrCreateAuthenticator").Single();
            var speculativeAuthenticatorField = typeof(DefaultAuthenticator).GetField("_speculativeAuthenticator", BindingFlags.NonPublic | BindingFlags.Instance);
            var speculativeHello = CreateConnectionDescription(new BsonDocument { { "ok", 1 }, { "maxWireVersion", WireVersion.Server70 }, { "speculativeAuthenticate", new BsonDocument("done", false) } });
            var plainHello = CreateConnectionDescription();
            var connection = new Mock<IConnection>().Object;

            // before CustomizeInitialHelloCommand there is no speculative authenticator: a new SCRAM-SHA-1 one is created
            speculativeAuthenticatorField.GetValue(authenticator).Should().BeNull();
            getOrCreate.Invoke(authenticator, new object[] { connection, speculativeHello }).Should().BeOfType<SaslAuthenticator>().Which.Name.Should().Be("SCRAM-SHA-1");

            var hello = authenticator.CustomizeInitialHelloCommand(operationContext, new BsonDocument("hello", 1));
            hello["saslSupportedMechs"].Should().Be(new BsonString("admin.u"));
            hello["speculativeAuthenticate"]["mechanism"].Should().Be(new BsonString("SCRAM-SHA-256"));
            hello["speculativeAuthenticate"]["db"].Should().Be(new BsonString("admin"));

            // F7: GetOrCreateAuthenticator returns the speculative authenticator only when it exists and the reply speculated
            var speculativeAuthenticator = speculativeAuthenticatorField.GetValue(authenticator);
            speculativeAuthenticator.Should().BeOfType<SaslAuthenticator>();
            getOrCreate.Invoke(authenticator, new object[] { connection, speculativeHello }).Should().BeSameAs(speculativeAuthenticator);
            getOrCreate.Invoke(authenticator, new object[] { connection, plainHello }).Should().NotBeSameAs(speculativeAuthenticator);

            // F7: a null evidence (a connection string without a password) flows unchanged into the SCRAM factory, which
            // rejects it with NotSupportedException, as before
            var withoutPassword = new DefaultAuthenticator(identity, null, endPoints, serverApi: null);
            Record.Exception(() => withoutPassword.CustomizeInitialHelloCommand(operationContext, new BsonDocument("hello", 1))).Should().BeOfType<NotSupportedException>();
        }

        [Fact]
        public void MongoDBX509Authenticator_adds_the_user_only_when_it_has_one()
        {
            using var operationContext = CreateOperationContext();

            var hello = new MongoDBX509Authenticator(null, null).CustomizeInitialHelloCommand(operationContext, new BsonDocument("hello", 1));
            hello.Should().Be(new BsonDocument { { "hello", 1 }, { "speculativeAuthenticate", new BsonDocument { { "authenticate", 1 }, { "mechanism", "MONGODB-X509" } } } });

            hello = new MongoDBX509Authenticator("CN=client", null).CustomizeInitialHelloCommand(operationContext, new BsonDocument("hello", 1));
            hello["speculativeAuthenticate"].Should().Be(new BsonDocument { { "authenticate", 1 }, { "mechanism", "MONGODB-X509" }, { "user", "CN=client" } });

            // pre-existing (1i): an empty username is rejected
            Record.Exception(() => new MongoDBX509Authenticator("", null)).Should().BeOfType<ArgumentException>();
        }

        [Fact]
        public void UsernamePasswordCredential_rejects_a_missing_username()
        {
            // the F3 hybrid wording of Task 2 relies on this: a username-less identity throws ArgumentNullException("username")
            Record.Exception(() => new UsernamePasswordCredential("admin", null, "fake")).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("username");
            Record.Exception(() => new UsernamePasswordCredential("admin", "u", (System.Security.SecureString)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("password");

            var credential = new UsernamePasswordCredential("admin", "u", "fa\u00ADke");
            credential.Username.Should().Be("u");
            credential.GetInsecurePassword().Should().Be("fa\u00ADke");
            SecureStringHelper.ToInsecureString(credential.SaslPreppedPassword).Should().Be("fake");
        }
    }
}
#endif
