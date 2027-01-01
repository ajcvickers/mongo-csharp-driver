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
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver.Authentication;
using MongoDB.Driver.Authentication.External;
using MongoDB.Driver.Authentication.Gssapi;
using MongoDB.Driver.Authentication.Gssapi.Libgssapi;
using MongoDB.Driver.Authentication.Gssapi.Sspi;
using MongoDB.Driver.Authentication.Oidc;
using MongoDB.Driver.Authentication.Plain;
using MongoDB.Driver.Authentication.ScramSha;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
using MongoDB.Driver.TestHelpers.Core;
using Moq;
using Xunit;
using LibgssapiNativeMethods = MongoDB.Driver.Authentication.Gssapi.Libgssapi.NativeMethods;
using SspiNativeMethods = MongoDB.Driver.Authentication.Gssapi.Sspi.NativeMethods;

namespace MongoDB.Driver.Tests.Authentication
{
    // Contract tests for the nullable rollout of the Driver's internal Authentication types (Pass 2f): annotations that
    // encode a deliberate decision must be visible through reflection. Every type here is internal (reached through the
    // test project's InternalsVisibleTo, or through BindingFlags.NonPublic for private members). These tests never connect
    // to a server, never open a socket (HTTP requests are answered by a fake HttpMessageHandler or a fake IHttpClientWrapper),
    // never call native code, never read real environment variables or files, register
    // nothing globally (they only read the default MongoClientSettings.Extensions.SaslMechanisms registry), and use only
    // obviously fake credentials.
    public class NullableInternalAuthenticationContractTests
    {
        private static readonly NullabilityInfoContext s_context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, string name) =>
            s_context.Create(method.GetParameters().Single(p => p.Name == name));

        private static NullabilityInfo Return(MethodInfo method) =>
            s_context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(property);
        }

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(field);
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
                s_context.Create(parameter).ReadState.Should().Be(expected, $"{method.DeclaringType.Name}.{method.Name} parameter {parameter.Name}");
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
        // positions differ) are keyed "Type.Method/N(parameter)" and "Type.Method/N()", N being the parameter count, and those
        // in signatureKeyed (overloads of the same arity) "Type.Method[T1,T2](parameter)", T1, T2 being the parameter type names
        private static List<string> SweepAll(IEnumerable<Type> types, string[] nullable, ICollection<string> failures, string[] arityKeyed = null, string[] signatureKeyed = null)
        {
            var visited = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static bool IsGenerated(MemberInfo m) => m.Name.StartsWith("<") || m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false);
            static bool IsValueByRef(ParameterInfo p) => p.ParameterType.IsByRef && p.ParameterType.GetElementType().IsValueType;
            foreach (var type in types)
            {
                foreach (var property in type.GetProperties(flags).Where(p => !IsGenerated(p)))
                {
                    CheckPosition(s_context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable, checkWriteState: property.SetMethod != null);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum && !IsGenerated(f)))
                {
                    CheckPosition(s_context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable);
                }

                var methods = type.GetMethods(flags).Where(m => !IsGenerated(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(flags).Where(c => !IsGenerated(c))))
                {
                    var name = signatureKeyed != null && signatureKeyed.Contains($"{type.Name}.{method.Name}")
                        ? $"{method.Name}[{string.Join(",", method.GetParameters().Select(p => p.ParameterType.Name))}]"
                        : arityKeyed != null && arityKeyed.Contains($"{type.Name}.{method.Name}") ? $"{method.Name}/{method.GetParameters().Length}" : method.Name;
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(s_context.Create(methodInfo.ReturnParameter), $"{type.Name}.{name}()", visited, failures, nullable);
                    }

                    foreach (var parameter in method.GetParameters().Where(p => !IsValueByRef(p)))
                    {
                        CheckPosition(s_context.Create(parameter), $"{type.Name}.{name}({parameter.Name})", visited, failures, nullable);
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
                        s_context.Create(targetParameters[j]).ReadState.Should().Be(NullabilityState.Nullable, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} (widened)");
                        s_context.Create(interfaceParameters[j]).ReadState.Should().Be(NullabilityState.NotNull, $"{@interface.Name}.{interfaceMethod.Name} parameter {interfaceParameters[j].Name} (widened)");
                        continue;
                    }

                    s_context.Create(targetParameters[j]).ReadState.Should().Be(s_context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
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
                        var syncInfo = s_context.Create(syncParameters[i]);
                        var asyncInfo = s_context.Create(allAsyncParameters[i]);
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

            // true with the reply and a null continue step (CustomizeInitialHelloCommand never ran: the step is null on the true path; the OIDC cached-credentials speculative step returns (payload, null), so the step out has no flow attribute)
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

        // ---- Task 2: SCRAM-SHA-1/256 and PLAIN ----

        private static SaslConversation CreateSaslConversation()
        {
            var endPoint = new DnsEndPoint("localhost", 27017);
            return new SaslConversation(new ConnectionId(new ServerId(new ClusterId(), endPoint)), endPoint);
        }

        // every type declared in the 10 Task 2 files (ScramCache.cs declares ScramCache, ScramCacheKey and ScramCacheEntry;
        // none declares a nested type)
        private static Type[] Task2Types() => new[]
        {
            typeof(IScramShaAlgorithm), typeof(ScramSha1Algorithm), typeof(ScramSha256Algorithm), typeof(ScramCache),
            typeof(ScramCacheKey), typeof(ScramCacheEntry), typeof(ScramShaFirstSaslStep), typeof(ScramShaSecondSaslStep),
            typeof(ScramShaLastSaslStep), typeof(ScramShaSaslMechanism), typeof(PlainSaslStep), typeof(PlainSaslMechanism)
        };

        // the 4 ISaslStep implementers of Task 2
        private static Type[] Task2Steps() => new[]
        {
            typeof(ScramShaFirstSaslStep), typeof(ScramShaSecondSaslStep), typeof(ScramShaLastSaslStep), typeof(PlainSaslStep)
        };

        // the nullable reference positions: F10, the cache key and entry (null until the first Add), the cache's Try* out,
        // Equals(object?) and the private SecureString comparison (P3: it returns false for a null); F1, the 4 steps copy
        // the 1g ISaslStep inputs (null on the speculative first step); F2, both mechanisms copy the 1g speculative step
        // and Try* out, and SCRAM's Initialize is widened (its own CreateSpeculativeAuthenticationStep passes null, null);
        // F11, the PLAIN NUL check (StringUtilities.ContainsNul accepts null; MongoCredential passes the string? username)
        private static string[] Task2Nullable() => new[]
        {
            "ScramCache._cacheKey", "ScramCache._cachedEntry", "ScramCache.TryGet(entry)",
            "ScramCacheKey.Equals[Object](obj)", "ScramCacheKey.Equals[SecureString,SecureString](x)", "ScramCacheKey.Equals[SecureString,SecureString](y)",
            "ScramShaFirstSaslStep.Execute(conversation)", "ScramShaFirstSaslStep.Execute(bytesReceivedFromServer)",
            "ScramShaFirstSaslStep.ExecuteAsync(conversation)", "ScramShaFirstSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "ScramShaSecondSaslStep.Execute(conversation)", "ScramShaSecondSaslStep.Execute(bytesReceivedFromServer)",
            "ScramShaSecondSaslStep.ExecuteAsync(conversation)", "ScramShaSecondSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "ScramShaLastSaslStep.Execute(conversation)", "ScramShaLastSaslStep.Execute(bytesReceivedFromServer)",
            "ScramShaLastSaslStep.ExecuteAsync(conversation)", "ScramShaLastSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "PlainSaslStep.Execute(conversation)", "PlainSaslStep.Execute(bytesReceivedFromServer)",
            "PlainSaslStep.ExecuteAsync(conversation)", "PlainSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "ScramShaSaslMechanism.CreateSpeculativeAuthenticationStep()", "ScramShaSaslMechanism.Initialize(conversation)",
            "ScramShaSaslMechanism.Initialize(description)", "ScramShaSaslMechanism.TryHandleAuthenticationException(nextStep)",
            "PlainSaslMechanism.CreateSpeculativeAuthenticationStep()", "PlainSaslMechanism.TryHandleAuthenticationException(nextStep)",
            "PlainSaslMechanism.EnsureNoNulCharacters(username)", "PlainSaslMechanism.EnsureNoNulCharacters(password)"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var nullable = Task2Nullable();
            nullable.Should().HaveCount(30).And.OnlyHaveUniqueItems(); // F10 6 + F1 16 + F2 6 + F11 2

            var failures = new List<string>();
            var visited = SweepAll(Task2Types(), nullable, failures, signatureKeyed: new[] { "ScramCacheKey.Equals" });

            // the only nested nullable positions: the Task<(byte[]? BytesToSendToServer, ISaslStep? NextStep)> elements of the
            // 4 ExecuteAsync results (the 1g ISaslStep shape; the Execute tuples are value types, compared by Task2_interface_parity)
            failures.Should().BeEquivalentTo(Task2Steps().SelectMany(t => new[] { $"{t.Name}.ExecuteAsync() nested Byte[] is Nullable", $"{t.Name}.ExecuteAsync() nested ISaslStep is Nullable" }));
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(161); // every reference position of the 12 types (independent of the annotations), counted by hand:
            // IScramShaAlgorithm 9, ScramSha1Algorithm 9, ScramSha256Algorithm 12, ScramCache 6, ScramCacheKey 9, ScramCacheEntry 6,
            // ScramShaFirstSaslStep 16, ScramShaSecondSaslStep 18, ScramShaLastSaslStep 9, ScramShaSaslMechanism 39 (2 const
            // fields), PlainSaslStep 8, PlainSaslMechanism 20 (1 const field)
        }

        [Fact]
        public void Task2_pins()
        {
            // F19: the three [NotNullWhen(true)] of Task 2, and no other flow attribute in the 10 files
            FlowAttributes(Methods(typeof(ScramShaSaslMechanism), "TryHandleAuthenticationException").Single().GetParameters().Single(p => p.Name == "nextStep")).Should().Equal("NotNullWhenAttribute(True)");
            FlowAttributes(Methods(typeof(PlainSaslMechanism), "TryHandleAuthenticationException").Single().GetParameters().Single(p => p.Name == "nextStep")).Should().Equal("NotNullWhenAttribute(True)");
            FlowAttributes(Methods(typeof(ScramCache), "TryGet").Single().GetParameters().Single(p => p.Name == "entry")).Should().Equal("NotNullWhenAttribute(True)");
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var flowAttributeCount = Task2Types()
                .SelectMany(t => t.GetMethods(flags).Cast<MethodBase>().Concat(t.GetConstructors(flags)))
                .SelectMany(m => m.GetParameters().Concat(m is MethodInfo mi ? new[] { mi.ReturnParameter } : Array.Empty<ParameterInfo>()))
                .Sum(p => FlowAttributes(p).Length);
            flowAttributeCount.Should().Be(3);

            // the guarded or creator-evidenced inputs stay non-null: the mechanism factories (Ensure.IsNotNull on the context
            // and random), the cache (its only caller, ScramShaSecondSaslStep, passes a new key and entry), the steps (created
            // by the mechanisms and the previous step from non-null fields), and the credentials they carry
            foreach (var factory in new[] { "CreateScramSha1Mechanism", "CreateScramSha256Mechanism", "Create" }.SelectMany(n => Methods(typeof(ScramShaSaslMechanism), n)))
            {
                AssertParameters(factory);
                Return(factory).ReadState.Should().Be(NullabilityState.NotNull);
            }

            AssertParameters(Methods(typeof(PlainSaslMechanism), "Create").Single());
            AssertParameters(Methods(typeof(ScramCache), "Add").Single());
            AssertParameters(typeof(ScramCacheKey).GetConstructors(flags).Single());
            AssertParameters(typeof(ScramCacheEntry).GetConstructors(flags).Single());
            foreach (var step in Task2Steps())
            {
                AssertParameters(step.GetConstructors(flags).Single());
            }

            AssertParameters(Methods(typeof(PlainSaslMechanism), "Initialize").Single());
            Return(Methods(typeof(ScramShaSaslMechanism), "Initialize").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(PlainSaslMechanism), "Initialize").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ScramCacheEntry), "ClientKey").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ScramCacheEntry), "ServerKey").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task2_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            var execute = Methods(typeof(ISaslStep), "Execute").Single();
            Param(execute, "conversation").ReadState.Should().Be(NullabilityState.Nullable);
            GenericArgumentStates(Return(execute)).Should().Equal(NullabilityState.Nullable, NullabilityState.Nullable);
            Return(Methods(typeof(ISaslMechanism), "CreateSpeculativeAuthenticationStep").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(ISaslMechanism), "Initialize").Single(), "conversation").ReadState.Should().Be(NullabilityState.NotNull);
            FlowAttributes(Methods(typeof(ISaslMechanism), "TryHandleAuthenticationException").Single().GetParameters().Single(p => p.Name == "nextStep")).Should().Equal("NotNullWhenAttribute(True)");
            Return(Methods(typeof(IScramShaAlgorithm), "Hi").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(IScramShaAlgorithm), "Hi").Single(), "credentials").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(IScramShaAlgorithm), "Hmac").Single(), "key").ReadState.Should().Be(NullabilityState.NotNull);

            foreach (var step in Task2Steps())
            {
                AssertInterfaceParity(step, typeof(ISaslStep));
            }

            // F2: SCRAM's Initialize accepts the null, null of its own CreateSpeculativeAuthenticationStep (wider than the interface)
            AssertInterfaceParity(typeof(ScramShaSaslMechanism), typeof(ISaslMechanism), "Initialize(conversation)", "Initialize(description)");
            AssertInterfaceParity(typeof(PlainSaslMechanism), typeof(ISaslMechanism));
            AssertInterfaceParity(typeof(ScramSha1Algorithm), typeof(IScramShaAlgorithm));
            AssertInterfaceParity(typeof(ScramSha256Algorithm), typeof(IScramShaAlgorithm));
        }

        [Fact]
        public void Task2_async_twin_parity()
        {
            foreach (var step in Task2Steps())
            {
                AssertAsyncTwinParity(step).Should().Be(1, step.Name);
            }
        }

        [Fact]
        public void ScramShaSaslMechanism_runs_the_RFC_7677_SCRAM_SHA_256_example_conversation()
        {
            // RFC 7677 section 3 (user "user", password "pencil"), as in ScramSha256AuthenticatorTests; no server is involved
            const string clientNonce = "rOprNGfwEbeRWgbNEkqO";
            const string serverFirstMessage = "r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096";
            const string clientFinalMessage = "c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,p=dHzbZapWIk4jUhN+Ute9ytag9zjfMHgsqmmiz7AndVQ=";
            const string serverFinalMessage = "v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=";
            var random = new Mock<IRandom>();
            random.Setup(r => r.GenerateString(20, It.IsAny<string>())).Returns(clientNonce);
            var context = new SaslContext { Mechanism = "SCRAM-SHA-256", Identity = new MongoInternalIdentity("admin", "user"), IdentityEvidence = new PasswordEvidence("pencil") };
            var mechanism = ScramShaSaslMechanism.CreateScramSha256Mechanism(context, random.Object);
            using var conversation = CreateSaslConversation();

            // F2: SCRAM speculates, and the first step ignores its inputs (SaslAuthenticator passes null, null speculatively)
            var firstStep = mechanism.CreateSpeculativeAuthenticationStep();
            firstStep.Should().BeOfType<ScramShaFirstSaslStep>();
            mechanism.Initialize(null, null).Should().BeOfType<ScramShaFirstSaslStep>();
            var (clientFirst, secondStep) = firstStep.Execute(null, null, CancellationToken.None);
            Encoding.UTF8.GetString(clientFirst).Should().Be($"n,,n=user,r={clientNonce}");
            secondStep.Should().BeOfType<ScramShaSecondSaslStep>();
            var (asyncClientFirst, _) = firstStep.ExecuteAsync(null, null, CancellationToken.None).GetAwaiter().GetResult();
            asyncClientFirst.Should().Equal(clientFirst);

            var (clientFinal, lastStep) = secondStep.Execute(conversation, Encoding.UTF8.GetBytes(serverFirstMessage), CancellationToken.None);
            Encoding.UTF8.GetString(clientFinal).Should().Be(clientFinalMessage);
            lastStep.Should().BeOfType<ScramShaLastSaslStep>();
            var (cachedClientFinal, _) = secondStep.ExecuteAsync(conversation, Encoding.UTF8.GetBytes(serverFirstMessage), CancellationToken.None).GetAwaiter().GetResult();
            cachedClientFinal.Should().Equal(clientFinal, "the second run uses the ScramCache entry of the first");

            var (finalBytes, noStep) = lastStep.Execute(conversation, Encoding.UTF8.GetBytes(serverFinalMessage), CancellationToken.None);
            finalBytes.Should().BeEmpty();
            noStep.Should().BeNull();

            // the server nonce must extend the client nonce; pre-existing (F21, recorded, not fixed): no inner exception
            var wrongServerFirst = Encoding.UTF8.GetBytes("r=other,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096");
            var wrongNonce = Record.Exception(() => secondStep.Execute(conversation, wrongServerFirst, CancellationToken.None));
            wrongNonce.Should().BeOfType<MongoAuthenticationException>().Which.Message.Should().Be("Server sent an invalid nonce.");
            wrongNonce.InnerException.Should().BeNull();

            // F1 hybrid exception halves: null bytes throw ArgumentNullException from Encoding.GetString, and a null
            // conversation throws NullReferenceException on an invalid nonce, as before
            Record.Exception(() => secondStep.Execute(conversation, null, CancellationToken.None)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("bytes");
            Record.Exception(() => secondStep.Execute(null, wrongServerFirst, CancellationToken.None)).Should().BeOfType<NullReferenceException>();
        }

        [Fact]
        public void ScramShaSaslMechanism_requires_a_password_and_an_identity_with_a_username()
        {
            using var conversation = CreateSaslConversation();
            var mechanism = ScramShaSaslMechanism.CreateScramSha1Mechanism(new SaslContext { Mechanism = "SCRAM-SHA-1", Identity = new MongoInternalIdentity("admin", "u"), IdentityEvidence = new PasswordEvidence("fake") });
            mechanism.CreateSpeculativeAuthenticationStep().Should().BeOfType<ScramShaFirstSaslStep>();
            var exception = new MongoAuthenticationException(conversation.ConnectionId, "fake");
            mechanism.TryHandleAuthenticationException(exception, mechanism.Initialize(conversation, CreateConnectionDescription()), conversation, CreateConnectionDescription(), out var nextStep).Should().BeFalse();
            nextStep.Should().BeNull();

            // F3 exception halves: without an identity the factory throws NullReferenceException, and a username-less identity
            // throws ArgumentNullException("username") from UsernamePasswordCredential, as before; no password: NotSupportedException
            Record.Exception(() => ScramShaSaslMechanism.CreateScramSha256Mechanism(new SaslContext { Mechanism = "SCRAM-SHA-256", IdentityEvidence = new PasswordEvidence("fake") }))
                .Should().BeOfType<NullReferenceException>();
            Record.Exception(() => ScramShaSaslMechanism.CreateScramSha256Mechanism(new SaslContext { Mechanism = "SCRAM-SHA-256", Identity = new MongoX509Identity(null), IdentityEvidence = new PasswordEvidence("fake") }))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("username");
            Record.Exception(() => ScramShaSaslMechanism.CreateScramSha256Mechanism(new SaslContext { Mechanism = "SCRAM-SHA-256", Identity = new MongoInternalIdentity("admin", "u") }))
                .Should().BeOfType<NotSupportedException>();
        }

        [Fact]
        public void ScramCache_TryGet_returns_the_entry_only_for_an_equal_key()
        {
            static ScramCacheKey Key(string password, byte salt, int iterationCount) =>
                new ScramCacheKey(SecureStringHelper.ToSecureString(password), new byte[] { 1, 2, salt }, iterationCount);

            var cache = new ScramCache();
            var key = Key("fake", 3, 4096);
            cache.TryGet(key, out var entry).Should().BeFalse();
            entry.Should().BeNull();

            var added = new ScramCacheEntry(new byte[] { 4 }, new byte[] { 5 });
            cache.Add(key, added);
            cache.TryGet(Key("fake", 3, 4096), out entry).Should().BeTrue();
            entry.Should().BeSameAs(added);
            cache.TryGet(Key("fake", 3, 4095), out entry).Should().BeFalse();
            entry.Should().BeNull();
            cache.TryGet(Key("other", 3, 4096), out entry).Should().BeFalse();
            cache.TryGet(Key("fake", 4, 4096), out entry).Should().BeFalse();

            // F10: Equals(object?) is false for null; pre-existing (recorded, not fixed): it compares obj.GetType() with
            // itself, so an argument of another type throws InvalidCastException instead of returning false
            key.Equals(null).Should().BeFalse();
            key.Equals(key).Should().BeTrue();
            Record.Exception(() => key.Equals("fake")).Should().BeOfType<InvalidCastException>();

            // P3: the private SecureString comparison accepts null
            var equalsSecureStrings = typeof(ScramCacheKey).GetMethod("Equals", BindingFlags.NonPublic | BindingFlags.Instance, new[] { typeof(System.Security.SecureString), typeof(System.Security.SecureString) });
            equalsSecureStrings.Invoke(key, new object[] { SecureStringHelper.ToSecureString("fake"), null }).Should().Be(false);
            equalsSecureStrings.Invoke(key, new object[] { null, null }).Should().Be(true);
        }

        [Fact]
        public void ScramShaLastSaslStep_accepts_only_the_expected_server_signature()
        {
            const string serverFinalMessage = "v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=";
            var step = new ScramShaLastSaslStep(Convert.FromBase64String("6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4="));
            using var conversation = CreateSaslConversation();

            var (bytes, next) = step.Execute(conversation, Encoding.UTF8.GetBytes(serverFinalMessage), CancellationToken.None);
            bytes.Should().BeEmpty();
            next.Should().BeNull();
            var (asyncBytes, asyncNext) = step.ExecuteAsync(conversation, Encoding.UTF8.GetBytes(serverFinalMessage), CancellationToken.None).GetAwaiter().GetResult();
            asyncBytes.Should().BeEmpty();
            asyncNext.Should().BeNull();

            // a wrong or truncated signature; pre-existing (F21, recorded, not fixed): no inner exception
            foreach (var wrong in new[] { "v=" + Convert.ToBase64String(new byte[32]), "v=" + Convert.ToBase64String(new byte[31]) })
            {
                var exception = Record.Exception(() => step.Execute(conversation, Encoding.UTF8.GetBytes(wrong), CancellationToken.None));
                exception.Should().BeOfType<MongoAuthenticationException>().Which.Message.Should().Be("Server signature was invalid.");
                ((MongoAuthenticationException)exception).ConnectionId.Should().BeSameAs(conversation.ConnectionId);
                exception.InnerException.Should().BeNull();
            }

            // F1 hybrid exception halves: null bytes throw ArgumentNullException from Encoding.GetString, and a null
            // conversation throws NullReferenceException only on an invalid signature, as before
            Record.Exception(() => step.Execute(conversation, null, CancellationToken.None)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("bytes");
            Record.Exception(() => step.Execute(null, Encoding.UTF8.GetBytes("v=" + Convert.ToBase64String(new byte[32])), CancellationToken.None)).Should().BeOfType<NullReferenceException>();
            step.Execute(null, Encoding.UTF8.GetBytes(serverFinalMessage), CancellationToken.None).NextStep.Should().BeNull();
        }

        [Fact]
        public void PlainSaslMechanism_rejects_NUL_characters_and_does_not_speculate()
        {
            // F11: null is accepted (no NUL), a NUL in either value is rejected with the spec message (DRIVERS-3599)
            PlainSaslMechanism.EnsureNoNulCharacters(null, null);
            PlainSaslMechanism.EnsureNoNulCharacters("u", "fake");
            Record.Exception(() => PlainSaslMechanism.EnsureNoNulCharacters("a\0b", "p")).Should().BeOfType<ArgumentException>()
                .Which.Message.Should().Be("PLAIN authentication username/password cannot contain NUL characters.");
            Record.Exception(() => PlainSaslMechanism.EnsureNoNulCharacters(null, "p\0")).Should().BeOfType<ArgumentException>();

            using var conversation = CreateSaslConversation();
            var description = CreateConnectionDescription();
            var mechanism = PlainSaslMechanism.Create(new SaslContext { Mechanism = "PLAIN", Identity = new MongoExternalIdentity("$external", "u"), IdentityEvidence = new PasswordEvidence("fake") });
            mechanism.CreateSpeculativeAuthenticationStep().Should().BeNull();
            var step = mechanism.Initialize(conversation, description);
            var (payload, next) = step.Execute(null, null, CancellationToken.None);
            payload.Should().Equal(Encoding.UTF8.GetBytes("\0u\0fake"));
            next.Should().BeNull();
            var (asyncPayload, asyncNext) = step.ExecuteAsync(null, null, CancellationToken.None).GetAwaiter().GetResult();
            asyncPayload.Should().Equal(payload);
            asyncNext.Should().BeNull();
            mechanism.TryHandleAuthenticationException(new MongoAuthenticationException(conversation.ConnectionId, "fake"), step, conversation, description, out var nextStep).Should().BeFalse();
            nextStep.Should().BeNull();

            // F3 exception halves: without an identity the factory throws NullReferenceException, and a username-less identity
            // throws ArgumentNullException("username") from UsernamePasswordCredential, as before; a NUL is rejected first
            Record.Exception(() => PlainSaslMechanism.Create(new SaslContext { Mechanism = "PLAIN", IdentityEvidence = new PasswordEvidence("fake") }))
                .Should().BeOfType<NullReferenceException>();
            Record.Exception(() => PlainSaslMechanism.Create(new SaslContext { Mechanism = "PLAIN", Identity = new MongoX509Identity(null), IdentityEvidence = new PasswordEvidence("fake") }))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("username");
            Record.Exception(() => PlainSaslMechanism.Create(new SaslContext { Mechanism = "PLAIN", Identity = new MongoExternalIdentity("$external", "u"), IdentityEvidence = new PasswordEvidence("fa\0ke") }))
                .Should().BeOfType<ArgumentException>();
        }

        // ---- Task 3: OIDC and the External cloud credential providers ----

        private static readonly EndPoint[] s_oidcEndPoints = { new DnsEndPoint("localhost", 27017) };

        private static OidcConfiguration CreateOidcConfiguration(string principalName, params (string Key, object Value)[] properties) =>
            new OidcConfiguration(s_oidcEndPoints, principalName, properties.Select(p => new KeyValuePair<string, object>(p.Key, p.Value)));

        private static Mock<IOidcCallback> CreateOidcCallback(Func<OidcAccessToken> response)
        {
            var callback = new Mock<IOidcCallback>();
            callback.Setup(c => c.GetOidcAccessToken(It.IsAny<OidcCallbackParameters>(), It.IsAny<CancellationToken>())).Returns(response);
            callback.Setup(c => c.GetOidcAccessTokenAsync(It.IsAny<OidcCallbackParameters>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);
            return callback;
        }

        private sealed class FakeHttpMessageHandler : HttpMessageHandler
        {
            private readonly string _body;
            private readonly HttpStatusCode _statusCode;

            public FakeHttpMessageHandler(HttpStatusCode statusCode, string body)
            {
                _statusCode = statusCode;
                _body = body;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(_statusCode) { Content = new StringContent(_body), RequestMessage = request });
        }

        // every type declared in the 19 Task 3 files, including the two private nested HTTP helpers (HttpClientWrapper.cs also
        // declares IHttpClientWrapper, CacheableCredentialsProvider.cs ICredentialsCache<T>, the two provider files their
        // credentials, OidcCallbackAdapter.cs IOidcCallbackAdapter and OidcCallbackAdapterFactory.cs IOidcCallbackAdapterFactory)
        private static Type[] Task3Types() => new[]
        {
            typeof(IExternalCredentials), typeof(IExternalAuthenticationCredentialsProvider<>), typeof(IHttpClientWrapper), typeof(HttpClientWrapper),
            typeof(ICredentialsCache<>), typeof(CacheableCredentialsProvider<>), typeof(AzureCredentials), typeof(AzureAuthenticationCredentialsProvider),
            Nested(typeof(AzureAuthenticationCredentialsProvider), "AzureHttpClientHelper"), typeof(GcpCredentials), typeof(GcpAuthenticationCredentialsProvider),
            Nested(typeof(GcpAuthenticationCredentialsProvider), "GcpHttpClientHelper"), typeof(ExternalCredentialsAuthenticators),
            typeof(OidcCredentials), typeof(OidcConfiguration), typeof(HttpRequestOidcCallback), typeof(AzureOidcCallback), typeof(GcpOidcCallback),
            typeof(FileOidcCallback), typeof(IOidcCallbackAdapter), typeof(OidcCallbackAdapter), typeof(IOidcCallbackAdapterFactory),
            typeof(OidcCallbackAdapterCachingFactory), typeof(OidcSaslStep), typeof(OidcCachedCredentialsSaslStep), typeof(OidcObtainCredentialsSaslStep),
            typeof(OidcSaslMechanism)
        };

        // the 2 ISaslStep implementers of Task 3
        private static Type[] Task3Steps() => new[] { typeof(OidcCachedCredentialsSaslStep), typeof(OidcObtainCredentialsSaslStep) };

        // the nullable reference positions: F12, OidcConfiguration's principal name (the identity's optional username) and the
        // three mechanism properties (each null unless present; ValidateOptions requires exactly one of ENVIRONMENT and
        // OIDC_CALLBACK), Equals(object?), the FileOidcCallback default path (only k8s passes one); F13, the adapter's cached
        // credentials (null until the first callback response, and after an invalidation), InvalidateCachedCredentials(null)
        // (invalidate whatever is cached), the step's used credentials (null until PreparePayload), the two steps copy the 1g
        // ISaslStep inputs (both ignore them), the obtain step's principal name; F2, the mechanism copies the 1g speculative step
        // and Try* out. The generic CacheableCredentialsProvider<TCredentials> positions are pinned by raw flags in Task3_pins.
        private static string[] Task3Nullable() => new[]
        {
            "OidcConfiguration..ctor(principalName)", "OidcConfiguration.Callback", "OidcConfiguration.Environment",
            "OidcConfiguration.PrincipalName", "OidcConfiguration.TokenResource", "OidcConfiguration.Equals(obj)",
            "FileOidcCallback.CreateFromEnvironmentVariable(defaultPath)",
            "IOidcCallbackAdapter.CachedCredentials", "IOidcCallbackAdapter.InvalidateCachedCredentials(credentials)",
            "OidcCallbackAdapter._cachedCredentials", "OidcCallbackAdapter.CachedCredentials", "OidcCallbackAdapter.InvalidateCachedCredentials(credentials)",
            "OidcSaslStep.UsedCredentials",
            "OidcCachedCredentialsSaslStep.Execute(conversation)", "OidcCachedCredentialsSaslStep.Execute(bytesReceivedFromServer)",
            "OidcCachedCredentialsSaslStep.ExecuteAsync(conversation)", "OidcCachedCredentialsSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "OidcObtainCredentialsSaslStep._principalName", "OidcObtainCredentialsSaslStep..ctor(principalName)",
            "OidcObtainCredentialsSaslStep.Execute(conversation)", "OidcObtainCredentialsSaslStep.Execute(bytesReceivedFromServer)",
            "OidcObtainCredentialsSaslStep.ExecuteAsync(conversation)", "OidcObtainCredentialsSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "OidcSaslMechanism.CreateSpeculativeAuthenticationStep()", "OidcSaslMechanism.TryHandleAuthenticationException(nextStep)"
        };

        [Fact]
        public void Task3_reflection_sweep()
        {
            var nullable = Task3Nullable();
            nullable.Should().HaveCount(25).And.OnlyHaveUniqueItems(); // F12 7 + F13 16 + F2 2

            var failures = new List<string>();
            var visited = SweepAll(Task3Types(), nullable, failures, arityKeyed: new[] { "OidcSaslMechanism.Create" }, signatureKeyed: new[] { "HttpRequestOidcCallback.ProcessHttpResponse" });

            // the only nested nullable positions: the Task<(byte[]? BytesToSendToServer, ISaslStep? NextStep)> elements of the
            // 2 ExecuteAsync results (the 1g ISaslStep shape; the value-tuple and ValueTask results are pinned in Task3_pins)
            failures.Should().BeEquivalentTo(Task3Steps().SelectMany(t => new[] { $"{t.Name}.ExecuteAsync() nested Byte[] is Nullable", $"{t.Name}.ExecuteAsync() nested ISaslStep is Nullable" }));
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(170); // every reference position of the 27 types (independent of the annotations), counted by hand:
            // IExternalCredentials 0, IExternalAuthenticationCredentialsProvider 1, IHttpClientWrapper 3, HttpClientWrapper 6,
            // ICredentialsCache 0, CacheableCredentialsProvider 3 (its TCredentials positions are bare type parameters),
            // AzureCredentials 3, AzureAuthenticationCredentialsProvider 6, AzureHttpClientHelper 4, GcpCredentials 3,
            // GcpAuthenticationCredentialsProvider 4, GcpHttpClientHelper 4, ExternalCredentialsAuthenticators 9, OidcCredentials 4,
            // OidcConfiguration 13 (3 const fields), HttpRequestOidcCallback 11, AzureOidcCallback 5, GcpOidcCallback 5,
            // FileOidcCallback 13, IOidcCallbackAdapter 5, OidcCallbackAdapter 12, IOidcCallbackAdapterFactory 2,
            // OidcCallbackAdapterCachingFactory 12, OidcSaslStep 2, OidcCachedCredentialsSaslStep 7, OidcObtainCredentialsSaslStep 9,
            // OidcSaslMechanism 24 (1 const field)
        }

        [Fact]
        public void Task3_pins()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            // F19: the two [NotNullWhen(true)] of Task 3, and no other flow attribute in the 19 files
            FlowAttributes(Methods(typeof(OidcSaslMechanism), "TryHandleAuthenticationException").Single().GetParameters().Single(p => p.Name == "nextStep")).Should().Equal("NotNullWhenAttribute(True)");
            var isValidCache = Methods(typeof(CacheableCredentialsProvider<>), "IsValidCache").Single();
            FlowAttributes(isValidCache.GetParameters().Single()).Should().Equal("NotNullWhenAttribute(True)");
            var flowAttributeCount = Task3Types()
                .SelectMany(t => t.GetMethods(flags).Cast<MethodBase>().Concat(t.GetConstructors(flags)))
                .SelectMany(m => m.GetParameters().Concat(m is MethodInfo mi ? new[] { mi.ReturnParameter } : Array.Empty<ParameterInfo>()))
                .Sum(p => FlowAttributes(p).Length);
            flowAttributeCount.Should().Be(2);

            // F14 (raw flags: 1 not annotated, 2 annotated): the cache and its accessor are TCredentials? (default until a
            // credential with an expiration is fetched), as is IsValidCache's parameter; every provider returns a bare TCredentials
            NullableFlag(typeof(CacheableCredentialsProvider<>).GetField("_cachedCredentials", flags), 0).Should().Be(2);
            NullableFlag(typeof(CacheableCredentialsProvider<>).GetProperty("Credentials", flags), 0).Should().Be(2);
            NullableFlag(isValidCache.GetParameters().Single(), 0).Should().Be(2);
            foreach (var type in new[] { typeof(IExternalAuthenticationCredentialsProvider<>), typeof(CacheableCredentialsProvider<>) })
            {
                NullableFlag(Methods(type, "CreateCredentialsFromExternalSource").Single().ReturnParameter, 0).Should().Be(1, type.Name);
                NullableFlag(Methods(type, "CreateCredentialsFromExternalSourceAsync").Single().ReturnParameter, 1).Should().Be(1, type.Name);
            }

            // the non-zero InterfaceImpl carriers: the closed and open IExternalAuthenticationCredentialsProvider<T> and
            // ICredentialsCache<T> implementations carry a non-annotated type argument
            InterfaceImplNullableFlag(typeof(AzureAuthenticationCredentialsProvider), typeof(IExternalAuthenticationCredentialsProvider<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(GcpAuthenticationCredentialsProvider), typeof(IExternalAuthenticationCredentialsProvider<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(CacheableCredentialsProvider<>), typeof(IExternalAuthenticationCredentialsProvider<>), 1).Should().Be(1);
            InterfaceImplNullableFlag(typeof(CacheableCredentialsProvider<>), typeof(ICredentialsCache<>), 1).Should().Be(1);

            // the value-type results the sweep skips: GetCredentialsAsync's ValueTask<OidcCredentials> (F13: both twins throw on a
            // null callback response), PreparePayload's (byte[], ISaslStep?) (a payload or a throw; never a next step), and the
            // HTTP request parameters of the OIDC callbacks
            foreach (var type in new[] { typeof(IOidcCallbackAdapter), typeof(OidcCallbackAdapter) })
            {
                Return(Methods(type, "GetCredentials").Single()).ReadState.Should().Be(NullabilityState.NotNull);
                GenericArgumentStates(Return(Methods(type, "GetCredentialsAsync").Single())).Should().Equal(NullabilityState.NotNull);
            }

            var preparePayload = Methods(typeof(OidcSaslStep), "PreparePayload").Single();
            GenericArgumentStates(Return(preparePayload)).Should().Equal(NullabilityState.NotNull, NullabilityState.Nullable);
            foreach (var type in new[] { typeof(HttpRequestOidcCallback), typeof(AzureOidcCallback), typeof(GcpOidcCallback) })
            {
                GenericArgumentStates(Return(Methods(type, "GetHttpRequestParams").Single())).Should().Equal(new[] { NullabilityState.NotNull, NullabilityState.NotNull }, type.Name);
            }

            // Ruling: PreparePayload throws InvalidOperationException for a null credential (a guard), and every caller passes a
            // non-null one, so its parameter stays non-null (pinned by behavior in OidcSaslMechanism_speculates_only_with_cached_credentials_and_replays_only_a_cached_step)
            AssertParameters(preparePayload);
        }

        [Fact]
        public void Task3_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Return(Methods(typeof(IOidcCallback), "GetOidcAccessToken").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(IOidcCallback), "GetOidcAccessToken").Single(), "parameters").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IOidcCallbackAdapter), "CachedCredentials").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(IOidcCallbackAdapter), "InvalidateCachedCredentials").Single(), "credentials").ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(IOidcCallbackAdapterFactory), "Get").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(IHttpClientWrapper), "GetHttpContentAsync").Single(), "request").ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(Methods(typeof(IHttpClientWrapper), "GetHttpContentAsync").Single())).Should().Equal(NullabilityState.NotNull);
            Return(Methods(typeof(ISaslMechanism), "CreateSpeculativeAuthenticationStep").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            GenericArgumentStates(Return(Methods(typeof(ISaslStep), "Execute").Single())).Should().Equal(NullabilityState.Nullable, NullabilityState.Nullable);

            foreach (var step in Task3Steps())
            {
                AssertInterfaceParity(step, typeof(ISaslStep));
            }

            AssertInterfaceParity(typeof(OidcSaslMechanism), typeof(ISaslMechanism));
            AssertInterfaceParity(typeof(FileOidcCallback), typeof(IOidcCallback));
            AssertInterfaceParity(typeof(HttpRequestOidcCallback), typeof(IOidcCallback));
            AssertInterfaceParity(typeof(OidcCallbackAdapter), typeof(IOidcCallbackAdapter));
            AssertInterfaceParity(typeof(OidcCallbackAdapterCachingFactory), typeof(IOidcCallbackAdapterFactory));
            AssertInterfaceParity(typeof(HttpClientWrapper), typeof(IHttpClientWrapper));
            AssertInterfaceParity(typeof(AzureCredentials), typeof(IExternalCredentials));
            AssertInterfaceParity(typeof(GcpCredentials), typeof(IExternalCredentials));

            // the TCredentials results of the generic interface are compared through the raw flags of Task3_pins
            AssertInterfaceParity(typeof(AzureAuthenticationCredentialsProvider), typeof(IExternalAuthenticationCredentialsProvider<AzureCredentials>));
            AssertInterfaceParity(typeof(GcpAuthenticationCredentialsProvider), typeof(IExternalAuthenticationCredentialsProvider<GcpCredentials>));
            AssertInterfaceParity(typeof(CacheableCredentialsProvider<AzureCredentials>), typeof(IExternalAuthenticationCredentialsProvider<AzureCredentials>));
            AssertInterfaceParity(typeof(CacheableCredentialsProvider<AzureCredentials>), typeof(ICredentialsCache<AzureCredentials>));
        }

        [Fact]
        public void Task3_async_twin_parity()
        {
            foreach (var step in Task3Steps())
            {
                AssertAsyncTwinParity(step).Should().Be(1, step.Name);
            }

            AssertAsyncTwinParity(typeof(IOidcCallbackAdapter)).Should().Be(1); // GetCredentials, a ValueTask<OidcCredentials> twin
            AssertAsyncTwinParity(typeof(OidcCallbackAdapter)).Should().Be(2); // GetCredentials and Throttle
            AssertAsyncTwinParity(typeof(FileOidcCallback)).Should().Be(1);
            AssertAsyncTwinParity(typeof(HttpRequestOidcCallback)).Should().Be(1);
            AssertAsyncTwinParity(typeof(IExternalAuthenticationCredentialsProvider<>)).Should().Be(1);
            AssertAsyncTwinParity(typeof(CacheableCredentialsProvider<>)).Should().Be(1);
            AssertAsyncTwinParity(typeof(AzureAuthenticationCredentialsProvider)).Should().Be(1);
            AssertAsyncTwinParity(typeof(GcpAuthenticationCredentialsProvider)).Should().Be(1);
        }

        [Fact]
        public void OidcConfiguration_leaves_absent_properties_null_and_validates_the_combination()
        {
            // F12: each property is null unless present
            var test = CreateOidcConfiguration(null, ("ENVIRONMENT", "test"));
            test.Environment.Should().Be("test");
            test.PrincipalName.Should().BeNull();
            test.Callback.Should().BeNull();
            test.TokenResource.Should().BeNull();
            test.Equals(null).Should().BeFalse();
            test.Equals(CreateOidcConfiguration(null, ("ENVIRONMENT", "test"))).Should().BeTrue();

            var callback = Mock.Of<IOidcCallback>();
            var withCallback = CreateOidcConfiguration("fake-user", ("OIDC_CALLBACK", callback));
            withCallback.Environment.Should().BeNull();
            withCallback.Callback.Should().BeSameAs(callback);
            withCallback.PrincipalName.Should().Be("fake-user");

            // the premises of the three real '!' in OidcCallbackAdapterCachingFactory.CreateCallbackAdapter: neither (or both) of
            // ENVIRONMENT and OIDC_CALLBACK, an empty or unknown ENVIRONMENT, and azure/gcp without TOKEN_RESOURCE are rejected
            Record.Exception(() => CreateOidcConfiguration(null)).Should().BeOfType<MongoConfigurationException>();
            Record.Exception(() => CreateOidcConfiguration(null, ("ENVIRONMENT", "test"), ("OIDC_CALLBACK", callback))).Should().BeOfType<MongoConfigurationException>();
            Record.Exception(() => CreateOidcConfiguration(null, ("ENVIRONMENT", ""))).Should().BeOfType<MongoConfigurationException>();
            Record.Exception(() => CreateOidcConfiguration(null, ("ENVIRONMENT", "azure"))).Should().BeOfType<MongoConfigurationException>();
            Record.Exception(() => CreateOidcConfiguration(null, ("ENVIRONMENT", "gcp"), ("TOKEN_RESOURCE", ""))).Should().BeOfType<MongoConfigurationException>();
            CreateOidcConfiguration(null, ("ENVIRONMENT", "azure"), ("TOKEN_RESOURCE", "fake-resource")).TokenResource.Should().Be("fake-resource");
        }

        [Fact]
        public void OidcCallbackAdapter_caches_invalidates_and_rejects_a_null_callback_response()
        {
            var clock = FrozenClock.FreezeUtcNow();
            var parameters = new OidcCallbackParameters(1, null);
            var calls = 0;
            var callback = CreateOidcCallback(() => new OidcAccessToken($"fake-token-{++calls}", TimeSpan.FromMinutes(10)));
            using var adapter = new OidcCallbackAdapter(callback.Object, clock);

            // F13: nothing is cached before the first callback response
            adapter.CachedCredentials.Should().BeNull();
            var credentials = adapter.GetCredentials(parameters, CancellationToken.None);
            credentials.AccessToken.Should().Be("fake-token-1");
            adapter.CachedCredentials.Should().BeSameAs(credentials);
            adapter.GetCredentialsAsync(parameters, CancellationToken.None).AsTask().GetAwaiter().GetResult().Should().BeSameAs(credentials);
            calls.Should().Be(1);

            // invalidating other credentials (a step that used an older token) keeps the cache; the used or null credentials clear it
            adapter.InvalidateCachedCredentials(new OidcCredentials("fake-other", null, clock));
            adapter.CachedCredentials.Should().BeSameAs(credentials);
            adapter.InvalidateCachedCredentials(credentials);
            adapter.CachedCredentials.Should().BeNull();
            clock.AdvanceCurrentTime(TimeSpan.FromSeconds(1)); // past the 100 ms throttle
            var refreshed = adapter.GetCredentialsAsync(parameters, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            refreshed.AccessToken.Should().Be("fake-token-2");
            adapter.InvalidateCachedCredentials();
            adapter.CachedCredentials.Should().BeNull();

            // expired credentials are replaced
            clock.AdvanceCurrentTime(TimeSpan.FromSeconds(1));
            var expiring = adapter.GetCredentials(parameters, CancellationToken.None);
            clock.AdvanceCurrentTime(TimeSpan.FromMinutes(11));
            adapter.CachedCredentials.IsExpired.Should().BeTrue();
            adapter.GetCredentials(parameters, CancellationToken.None).Should().NotBeSameAs(expiring).And.BeSameAs(adapter.CachedCredentials);
            calls.Should().Be(4);

            // a null callback response throws InvalidOperationException (both twins) and caches nothing
            var nullCallback = CreateOidcCallback(() => null);
            using var nullAdapter = new OidcCallbackAdapter(nullCallback.Object, clock);
            Record.Exception(() => nullAdapter.GetCredentials(parameters, CancellationToken.None)).Should().BeOfType<InvalidOperationException>()
                .Which.Message.Should().Be("Unexpected response from OIDC Callback.");
            clock.AdvanceCurrentTime(TimeSpan.FromSeconds(1));
            Record.Exception(() => nullAdapter.GetCredentialsAsync(parameters, CancellationToken.None).AsTask().GetAwaiter().GetResult()).Should().BeOfType<InvalidOperationException>();
            nullAdapter.CachedCredentials.Should().BeNull();
        }

        [Fact]
        public void FileOidcCallback_uses_the_first_set_variable_or_the_default_path()
        {
            var noVariables = new Mock<IEnvironmentVariableProvider>();
            noVariables.Setup(e => e.GetEnvironmentVariable(It.IsAny<string>())).Returns((string)null);
            var file = new Mock<IFile>();
            file.Setup(f => f.ReadAllText("/fake/token")).Returns("fake-token");
            file.Setup(f => f.ReadAllTextAsync("/fake/token")).Returns(Task.FromResult("fake-token"));
            var fileSystem = new Mock<IFileSystemProvider>();
            fileSystem.Setup(f => f.File).Returns(file.Object);

            // F12 hybrid: without a set variable or a default path (the test environment), the constructor throws ArgumentNullException
            Record.Exception(() => FileOidcCallback.CreateFromEnvironmentVariable(noVariables.Object, fileSystem.Object, new[] { "OIDC_TOKEN_FILE" }))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("filePath");

            var callback = FileOidcCallback.CreateFromEnvironmentVariable(noVariables.Object, fileSystem.Object, new[] { "OIDC_TOKEN_FILE" }, "/fake/token");
            callback.FilePath.Should().Be("/fake/token");
            var token = callback.GetOidcAccessToken(new OidcCallbackParameters(1, null), CancellationToken.None);
            token.AccessToken.Should().Be("fake-token");
            token.ExpiresIn.Should().NotHaveValue();
            callback.GetOidcAccessTokenAsync(new OidcCallbackParameters(1, null), CancellationToken.None).GetAwaiter().GetResult().AccessToken.Should().Be("fake-token");

            var withVariable = EnvironmentVariableProviderMock.Create("AWS_WEB_IDENTITY_TOKEN_FILE=/fake/env");
            FileOidcCallback.CreateFromEnvironmentVariable(withVariable.Object, fileSystem.Object, new[] { "AZURE_FEDERATED_TOKEN_FILE", "AWS_WEB_IDENTITY_TOKEN_FILE" }, "/fake/token")
                .FilePath.Should().Be("/fake/env");
        }

        [Fact]
        public void OidcCallbackAdapterCachingFactory_wraps_the_environment_callback_or_the_user_callback()
        {
            var noVariables = new Mock<IEnvironmentVariableProvider>();
            noVariables.Setup(e => e.GetEnvironmentVariable(It.IsAny<string>())).Returns((string)null);
            var factory = new OidcCallbackAdapterCachingFactory(FrozenClock.FreezeUtcNow(), noVariables.Object, Mock.Of<IFileSystemProvider>());
            var wrappedCallback = typeof(OidcCallbackAdapter).GetField("_wrappedCallback", BindingFlags.NonPublic | BindingFlags.Instance);
            var tokenResource = typeof(AzureOidcCallback).GetField("_tokenResource", BindingFlags.NonPublic | BindingFlags.Instance);

            // the three real '!': azure and gcp receive the validated TOKEN_RESOURCE, and the adapter wraps a non-null callback
            using var azure = (OidcCallbackAdapter)factory.Get(CreateOidcConfiguration(null, ("ENVIRONMENT", "azure"), ("TOKEN_RESOURCE", "fake-resource")));
            tokenResource.GetValue(wrappedCallback.GetValue(azure).Should().BeOfType<AzureOidcCallback>().Subject).Should().Be("fake-resource");
            factory.Get(CreateOidcConfiguration(null, ("ENVIRONMENT", "azure"), ("TOKEN_RESOURCE", "fake-resource"))).Should().BeSameAs(azure);
            using var gcp = (OidcCallbackAdapter)factory.Get(CreateOidcConfiguration(null, ("ENVIRONMENT", "gcp"), ("TOKEN_RESOURCE", "fake-resource")));
            wrappedCallback.GetValue(gcp).Should().BeOfType<GcpOidcCallback>();
            using var k8s = (OidcCallbackAdapter)factory.Get(CreateOidcConfiguration(null, ("ENVIRONMENT", "k8s")));
            wrappedCallback.GetValue(k8s).Should().BeOfType<FileOidcCallback>().Which.FilePath.Should().Be("/var/run/secrets/kubernetes.io/serviceaccount/token");
            var callback = Mock.Of<IOidcCallback>();
            using var user = (OidcCallbackAdapter)factory.Get(CreateOidcConfiguration(null, ("OIDC_CALLBACK", callback)));
            wrappedCallback.GetValue(user).Should().BeSameAs(callback);

            // the FileOidcCallback hybrid through the factory: the test environment without OIDC_TOKEN_FILE throws ArgumentNullException
            Record.Exception(() => factory.Get(CreateOidcConfiguration(null, ("ENVIRONMENT", "test")))).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("filePath");
        }

        [Fact]
        public void OidcSaslMechanism_speculates_only_with_cached_credentials_and_replays_only_a_cached_step()
        {
            var clock = FrozenClock.FreezeUtcNow();
            var calls = 0;
            var callback = CreateOidcCallback(() => new OidcAccessToken($"fake-token-{++calls}", TimeSpan.FromMinutes(10)));
            using var adapter = new OidcCallbackAdapter(callback.Object, clock); // disposed here; OidcSaslMechanism.Dispose (not called in this test) would dispose it too
            var factory = new Mock<IOidcCallbackAdapterFactory>();
            factory.Setup(f => f.Get(It.IsAny<OidcConfiguration>())).Returns(adapter);
            var properties = new[] { new KeyValuePair<string, object>("OIDC_CALLBACK", callback.Object) };
            using var conversation = CreateSaslConversation();
            var description = CreateConnectionDescription();
            var mechanism = OidcSaslMechanism.Create(new SaslContext { Mechanism = "MONGODB-OIDC", ClusterEndPoints = s_oidcEndPoints, Identity = new MongoOidcIdentity(), MechanismProperties = properties }, factory.Object);
            mechanism.Configuration.PrincipalName.Should().BeNull();

            // F2/F13: no cached credentials, no speculative step; the obtain step sends { jwt: token } and ends the conversation
            mechanism.CreateSpeculativeAuthenticationStep().Should().BeNull();
            var obtainStep = mechanism.Initialize(conversation, description).Should().BeOfType<OidcObtainCredentialsSaslStep>().Subject;
            obtainStep.UsedCredentials.Should().BeNull();
            var (payload, next) = obtainStep.Execute(null, null, CancellationToken.None);
            payload.Should().Equal(new BsonDocument("jwt", "fake-token-1").ToBson());
            next.Should().BeNull();
            obtainStep.UsedCredentials.Should().BeSameAs(adapter.CachedCredentials);

            // cached and not expired: the speculative and the initial step use the cached credentials
            var cachedStep = mechanism.CreateSpeculativeAuthenticationStep().Should().BeOfType<OidcCachedCredentialsSaslStep>().Subject;
            cachedStep.ExecuteAsync(null, null, CancellationToken.None).GetAwaiter().GetResult().BytesToSendToServer.Should().Equal(payload);
            mechanism.Initialize(conversation, description).Should().BeOfType<OidcCachedCredentialsSaslStep>();

            // the replay rule: only an AuthenticationFailed (18) of the cached step is retried with a new obtain step; the failed
            // credentials are invalidated either way
            var authenticationFailed = new MongoCommandException(conversation.ConnectionId, "fake", null, new BsonDocument("code", 18));
            mechanism.TryHandleAuthenticationException(new MongoAuthenticationException(conversation.ConnectionId, "fake"), cachedStep, conversation, description, out var nextStep).Should().BeFalse();
            nextStep.Should().BeNull();
            adapter.CachedCredentials.Should().NotBeNull();
            mechanism.TryHandleAuthenticationException(authenticationFailed, cachedStep, conversation, description, out nextStep).Should().BeTrue();
            nextStep.Should().BeOfType<OidcObtainCredentialsSaslStep>();
            adapter.CachedCredentials.Should().BeNull();
            clock.AdvanceCurrentTime(TimeSpan.FromSeconds(1));
            nextStep.Execute(null, null, CancellationToken.None);
            adapter.CachedCredentials.AccessToken.Should().Be("fake-token-2");
            mechanism.TryHandleAuthenticationException(authenticationFailed, nextStep, conversation, description, out var noStep).Should().BeFalse();
            noStep.Should().BeNull();
            adapter.CachedCredentials.Should().BeNull();

            // expired cached credentials do not speculate (Initialize still uses them, as before); re-authentication clears them
            clock.AdvanceCurrentTime(TimeSpan.FromSeconds(1));
            mechanism.Initialize(conversation, description).Execute(null, null, CancellationToken.None);
            clock.AdvanceCurrentTime(TimeSpan.FromMinutes(11));
            mechanism.CreateSpeculativeAuthenticationStep().Should().BeNull();
            mechanism.Initialize(conversation, description).Should().BeOfType<OidcCachedCredentialsSaslStep>();
            mechanism.OnReAuthenticationRequired();
            adapter.CachedCredentials.Should().BeNull();

            // Ruling: PreparePayload rejects a null credential with InvalidOperationException (no caller passes one)
            var preparePayload = typeof(OidcSaslStep).GetMethod("PreparePayload", BindingFlags.NonPublic | BindingFlags.Instance);
            Record.Exception(() => preparePayload.Invoke(cachedStep, new object[] { null })).InnerException.Should().BeOfType<InvalidOperationException>()
                .Which.Message.Should().Be("OIDC credentials have not been provided.");

            // F3 exception halves: without an identity the factory throws NullReferenceException, and without end points or mechanism
            // properties (only a registry caller can omit them) the OidcConfiguration guards throw ArgumentNullException, as before
            Record.Exception(() => OidcSaslMechanism.Create(new SaslContext { Mechanism = "MONGODB-OIDC", ClusterEndPoints = s_oidcEndPoints, MechanismProperties = properties }, factory.Object))
                .Should().BeOfType<NullReferenceException>();
            Record.Exception(() => OidcSaslMechanism.Create(new SaslContext { Mechanism = "MONGODB-OIDC", Identity = new MongoOidcIdentity(), MechanismProperties = properties }, factory.Object))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("endPoints");
            Record.Exception(() => OidcSaslMechanism.Create(new SaslContext { Mechanism = "MONGODB-OIDC", ClusterEndPoints = s_oidcEndPoints, Identity = new MongoOidcIdentity() }, factory.Object))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("authMechanismProperties");
            factory.Verify(f => f.Get(It.IsAny<OidcConfiguration>()), Times.Once);
        }

        [Fact]
        public void OidcObtainCredentialsSaslStep_passes_the_optional_principal_name_to_the_callback()
        {
            var clock = FrozenClock.FreezeUtcNow();
            var adapter = new Mock<IOidcCallbackAdapter>(MockBehavior.Strict);
            var credentials = new OidcCredentials("fake-token", null, clock);
            adapter.Setup(a => a.GetCredentials(It.Is<OidcCallbackParameters>(p => p.Version == 1 && p.UserName == null), It.IsAny<CancellationToken>())).Returns(credentials);
            adapter.Setup(a => a.GetCredentialsAsync(It.Is<OidcCallbackParameters>(p => p.Version == 1 && p.UserName == null), It.IsAny<CancellationToken>())).Returns(new ValueTask<OidcCredentials>(credentials));
            var step = new OidcObtainCredentialsSaslStep(adapter.Object, null);

            step.Execute(null, null, CancellationToken.None).BytesToSendToServer.Should().Equal(new BsonDocument("jwt", "fake-token").ToBson());
            var (payload, next) = step.ExecuteAsync(null, null, CancellationToken.None).GetAwaiter().GetResult();
            payload.Should().Equal(new BsonDocument("jwt", "fake-token").ToBson());
            next.Should().BeNull();
            step.UsedCredentials.Should().BeSameAs(credentials);
        }

        [Fact]
        public void CacheableCredentialsProvider_caches_only_credentials_with_an_expiration()
        {
            var provider = new Mock<IExternalAuthenticationCredentialsProvider<AzureCredentials>>(MockBehavior.Strict);
            var expiring = new AzureCredentials("fake-token", DateTime.UtcNow.AddHours(1));
            provider.Setup(p => p.CreateCredentialsFromExternalSource(It.IsAny<CancellationToken>())).Returns(expiring);
            var subject = new CacheableCredentialsProvider<AzureCredentials>(provider.Object);
            var isValidCache = typeof(CacheableCredentialsProvider<AzureCredentials>).GetMethod("IsValidCache", BindingFlags.NonPublic | BindingFlags.Instance);

            // F14: nothing is cached until a credential with an expiration is fetched; IsValidCache is false for null
            subject.Credentials.Should().BeNull();
            isValidCache.Invoke(subject, new object[] { null }).Should().Be(false);
            subject.CreateCredentialsFromExternalSource().Should().BeSameAs(expiring);
            subject.Credentials.Should().BeSameAs(expiring);
            subject.CreateCredentialsFromExternalSource().Should().BeSameAs(expiring);
            provider.Verify(p => p.CreateCredentialsFromExternalSource(It.IsAny<CancellationToken>()), Times.Once);
            subject.Clear();
            subject.Credentials.Should().BeNull();

            // a credential without an expiration is returned but not cached; a failing fetch clears the cache and rethrows
            var nonExpiring = new AzureCredentials("fake-token-2", null);
            provider.Setup(p => p.CreateCredentialsFromExternalSourceAsync(It.IsAny<CancellationToken>())).ReturnsAsync(nonExpiring);
            subject.CreateCredentialsFromExternalSourceAsync().GetAwaiter().GetResult().Should().BeSameAs(nonExpiring);
            subject.Credentials.Should().BeNull();
            provider.Setup(p => p.CreateCredentialsFromExternalSource(It.IsAny<CancellationToken>())).Throws(new InvalidOperationException("fake"));
            Record.Exception(() => subject.CreateCredentialsFromExternalSource()).Should().BeOfType<InvalidOperationException>();
            subject.Credentials.Should().BeNull();

            // GcpCredentials never cache (no expiration, always refreshed)
            var gcp = new GcpCredentials("fake-token");
            gcp.Expiration.Should().NotHaveValue();
            gcp.ShouldBeRefreshed.Should().BeTrue();
        }

        [Fact]
        public void AzureAuthenticationCredentialsProvider_requests_the_IMDS_token_and_requires_an_access_token()
        {
            var wrapper = new Mock<IHttpClientWrapper>(MockBehavior.Strict);
            HttpRequestMessage request = null;
            string exceptionMessage = null;
            var response = "{ \"access_token\" : \"fake-token\", \"expires_in\" : \"3600\" }";
            wrapper
                .Setup(w => w.GetHttpContentAsync(It.IsAny<HttpRequestMessage>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<HttpRequestMessage, string, CancellationToken>((r, m, _) => { request = r; exceptionMessage = m; })
                .ReturnsAsync(() => response);
            var subject = new AzureAuthenticationCredentialsProvider(wrapper.Object);

            var before = DateTime.UtcNow;
            var credentials = subject.CreateCredentialsFromExternalSource(CancellationToken.None);
            credentials.AccessToken.Should().Be("fake-token");
            credentials.Expiration.Should().BeOnOrAfter(before.AddSeconds(3600));
            credentials.ShouldBeRefreshed.Should().BeFalse();
            using (request)
            {
                request.Method.Should().Be(HttpMethod.Get);
                request.RequestUri.Should().Be(new Uri("http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https://vault.azure.net"));
                request.Headers.GetValues("Metadata").Should().Equal("true");
                request.Headers.GetValues("Accept").Should().Equal("application/json");
                exceptionMessage.Should().Be("Failed to acquire IMDS access token.");
            }

            response = "{ \"expires_in\" : \"3600\" }";
            Record.Exception(() => subject.CreateCredentialsFromExternalSourceAsync(CancellationToken.None).GetAwaiter().GetResult()).Should().BeOfType<InvalidOperationException>()
                .Which.Message.Should().Be("Azure IMDS response must contain access_token.");
            request.Dispose();
        }

        [Fact]
        public void HttpClientWrapper_returns_the_content_and_wraps_a_failure()
        {
            using (var client = new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.OK, "fake-body")))
            using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/fake"))
            {
                new HttpClientWrapper(client).GetHttpContentAsync(request, "Fake failure.", CancellationToken.None).GetAwaiter().GetResult().Should().Be("fake-body");
            }

            // pre-existing (recorded, not fixed): a failure response's body is appended to the MongoClientException message
            using (var client = new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.InternalServerError, "fake-error-body")))
            using (var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/fake"))
            {
                var exception = Record.Exception(() => new HttpClientWrapper(client).GetHttpContentAsync(request, "Fake failure.", CancellationToken.None).GetAwaiter().GetResult());
                exception.Should().BeOfType<MongoClientException>().Which.Message.Should().Be("Fake failure. Response body: fake-error-body.");
                exception.InnerException.Should().BeOfType<HttpRequestException>();
            }
        }

        // ---- Task 4: the Windows SSPI interop and ISecurityContext ----

        // every type declared in the 18 Task 4 files (the SSPI files are not behind an #if, so their types exist on every target
        // framework). No test constructs SspiSecurityContext (its static constructor calls EnumerateSecurityPackages) or calls
        // any other DllImport: the behavior pins below use only managed code and Marshal.AllocHGlobal/Copy/FreeHGlobal.
        private static Type[] Task4Types() => new[]
        {
            typeof(ISecurityContext), typeof(AuthIdentity), typeof(AuthIdentityFlag), typeof(DataRepresentation), typeof(EncryptQualityOfProtection),
            typeof(SspiNativeMethods), typeof(QueryContextAttributes), typeof(SecurityBuffer), typeof(SecurityBufferDescriptor), typeof(SecurityBufferType),
            typeof(SecurityCredentialUse), typeof(SecurityPackageContextSizes), typeof(SecurityPackageInfo), typeof(SspiContextFlags), typeof(SspiHandle),
            typeof(SspiPackage), typeof(SspiSecurityContext), typeof(SspiSecurityCredential)
        };

        // the nullable reference positions: F16, ISecurityContext.Next (the first call passes no challenge; SSPI returns null for
        // an empty output token) copied by SspiSecurityContext, the SecurityBuffer(byte[], SecurityBufferType) array (P3: tested
        // for null), ToByteArray (its single-buffer branch returns null for an empty buffer); F17, the AcquireCredentialsHandle
        // principal (both call sites pass null), the marshaled AuthIdentity and SecurityPackageInfo strings (assigned null, or read
        // from native memory), the AuthIdentity and Acquire username and password (both tested), the context's credential
        // (nulled by Dispose)
        private static string[] Task4Nullable() => new[]
        {
            "ISecurityContext.Next()", "ISecurityContext.Next(challenge)",
            "SecurityBuffer..ctor/2(bytes)", "SecurityBufferDescriptor.ToByteArray()",
            "NativeMethods.AcquireCredentialsHandle(principal)",
            "AuthIdentity.Username", "AuthIdentity.Domain", "AuthIdentity..ctor(username)", "AuthIdentity..ctor(password)",
            "SecurityPackageInfo.Name", "SecurityPackageInfo.Comment",
            "SspiSecurityCredential.Acquire(username)", "SspiSecurityCredential.Acquire(password)",
            "SspiSecurityContext._credential", "SspiSecurityContext.Next()", "SspiSecurityContext.Next(challenge)"
        };

        [Fact]
        public void Task4_reflection_sweep()
        {
            var nullable = Task4Nullable();
            nullable.Should().HaveCount(16).And.OnlyHaveUniqueItems(); // F16 6 + F17 10

            var failures = new List<string>();
            var visited = SweepAll(Task4Types(), nullable, failures, arityKeyed: new[] { "SecurityBuffer..ctor" });

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(39); // every reference position of the 18 types (independent of the annotations), counted by hand:
            // ISecurityContext 6, AuthIdentity 4, the 9 enums 0, NativeMethods 9 (the 2 AcquireCredentialsHandle principal and
            // package, the first one's AuthIdentity, the 2 InitializeSecurityContext target names, CreateException's message and
            // result), SecurityBuffer 2, SecurityBufferDescriptor 3, SecurityPackageContextSizes 0, SecurityPackageInfo 2,
            // SspiHandle 0, SspiSecurityContext 10, SspiSecurityCredential 3
        }

        [Fact]
        public void Task4_pins()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            // F19: no flow attribute in the 18 files
            var flowAttributeCount = Task4Types()
                .SelectMany(t => t.GetMethods(flags).Cast<MethodBase>().Concat(t.GetConstructors(flags)))
                .SelectMany(m => m.GetParameters().Concat(m is MethodInfo mi ? new[] { mi.ReturnParameter } : Array.Empty<ParameterInfo>()))
                .Sum(p => FlowAttributes(p).Length);
            flowAttributeCount.Should().Be(0);

            // F16: DecryptMessage and EncryptMessage stay non-null in and out (their descriptors hold several buffers, and
            // ToByteArray's multi-buffer branch always allocates); the one-argument SecurityBuffer constructor dereferences its array
            foreach (var type in new[] { typeof(ISecurityContext), typeof(SspiSecurityContext) })
            {
                AssertParameters(Methods(type, "DecryptMessage").Single());
                Return(Methods(type, "DecryptMessage").Single()).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                AssertParameters(Methods(type, "EncryptMessage").Single());
                Return(Methods(type, "EncryptMessage").Single()).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            AssertParameters(typeof(SecurityBuffer).GetConstructor(new[] { typeof(byte[]) }));
            AssertParameters(typeof(SecurityBuffer).GetConstructor(new[] { typeof(byte[]), typeof(SecurityBufferType) }), "bytes");

            // F17: only the principal of the two AcquireCredentialsHandle declarations is nullable; the context's service principal
            // name and credential parameter stay non-null (SecurityContextFactory passes a built name and a just-acquired credential)
            foreach (var acquire in Methods(typeof(SspiNativeMethods), "AcquireCredentialsHandle"))
            {
                AssertParameters(acquire, "principal");
            }

            AssertParameters(typeof(SspiSecurityContext).GetConstructors(flags).Single(c => !c.IsStatic));
            Field(typeof(SspiSecurityContext), "_servicePrincipalName").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task4_interface_parity()
        {
            // the interface is annotated (oblivious positions on both sides would compare equal)
            Return(Methods(typeof(ISecurityContext), "Next").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(ISecurityContext), "Next").Single(), "challenge").ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(ISecurityContext), "DecryptMessage").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(ISecurityContext), "EncryptMessage").Single(), "plainTextBytes").ReadState.Should().Be(NullabilityState.NotNull);

            AssertInterfaceParity(typeof(SspiSecurityContext), typeof(ISecurityContext));
        }

        [Fact]
        public void SecurityBuffer_accepts_a_null_or_empty_array_only_with_a_buffer_type()
        {
            // F16 P3: a null or empty array gives an empty buffer without allocating
            foreach (var bytes in new[] { null, Array.Empty<byte>() })
            {
                var empty = new SecurityBuffer(bytes, SecurityBufferType.Data);
                empty.Count.Should().Be(0);
                empty.Token.Should().Be(IntPtr.Zero);
                empty.BufferType.Should().Be(SecurityBufferType.Data);
            }

            var buffer = new SecurityBuffer(new byte[] { 1, 2 }, SecurityBufferType.Stream);
            try
            {
                buffer.Count.Should().Be(2);
                buffer.Token.Should().NotBe(IntPtr.Zero);
            }
            finally
            {
                buffer.Free();
            }

            buffer.Token.Should().Be(IntPtr.Zero);

            // the one-argument constructor dereferences its array (non-null)
            Record.Exception(() => new SecurityBuffer((byte[])null)).Should().BeOfType<NullReferenceException>();
        }

        [Fact]
        public void AuthIdentity_stores_only_a_non_empty_username_and_password_and_zero_frees_the_password()
        {
            // F17: both inputs are optional; an empty username is stored as null (the net472 username! reads only a non-empty one)
            foreach (var username in new[] { null, "" })
            {
                using var identity = new AuthIdentity(username, null);
                identity.Username.Should().BeNull();
                identity.UsernameLength.Should().Be(0);
                identity.Domain.Should().BeNull();
                identity.DomainLength.Should().Be(0);
                identity.Password.Should().Be(IntPtr.Zero);
                identity.PasswordLength.Should().Be(0);
                identity.Flags.Should().Be(AuthIdentityFlag.Unicode);
            }

            var withPassword = new AuthIdentity("u", SecureStringHelper.ToSecureString("fake"));
            withPassword.Username.Should().Be("u");
            withPassword.UsernameLength.Should().Be(1);
            withPassword.Password.Should().NotBe(IntPtr.Zero);
            withPassword.PasswordLength.Should().Be(4);
            withPassword.Dispose();
            withPassword.Password.Should().Be(IntPtr.Zero);
        }

        [Fact]
        public void SecurityBufferDescriptor_ToByteArray_returns_null_only_for_an_empty_single_buffer()
        {
            // F16: the multi-buffer branch (DecryptMessage, EncryptMessage) always allocates
            var buffers = new[] { new SecurityBuffer(new byte[] { 1, 2 }, SecurityBufferType.Data), new SecurityBuffer(new byte[] { 3 }, SecurityBufferType.Stream) };
            var descriptor = new SecurityBufferDescriptor(buffers);
            try
            {
                descriptor.ToByteArray().Should().Equal(1, 2, 3);
            }
            finally
            {
                descriptor.Free();
                buffers[0].Free(); // Free skips the first buffer of a multi-buffer descriptor (pre-existing, recorded)
            }

            Record.Exception(() => descriptor.ToByteArray()).Should().BeOfType<InvalidOperationException>();

            // the single-buffer branch returns null for an empty buffer (an empty output token of Next)
            foreach (var single in new[] { new SecurityBufferDescriptor(new[] { new SecurityBuffer(Array.Empty<byte>(), SecurityBufferType.Data) }), new SecurityBufferDescriptor(0) })
            {
                var copy = single;
                try
                {
                    copy.ToByteArray().Should().BeNull();
                }
                finally
                {
                    copy.Free();
                }
            }

            var token = new SecurityBufferDescriptor(new byte[] { 4, 5 });
            try
            {
                token.ToByteArray().Should().Equal(4, 5);
            }
            finally
            {
                token.Free();
            }

            // the array constructor guards its input (non-null)
            Record.Exception(() => new SecurityBufferDescriptor((SecurityBuffer[])null)).Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("buffers");
        }

        // ---- Task 5: the libgssapi interop and the GSSAPI mechanism ----

        private static object PrivateField(object instance, string name) =>
            instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance);

        private sealed class UnsupportedEndPoint : EndPoint
        {
        }

        // every type declared in the 15 Task 5 files (GssEnums.cs declares GssCode, GssCredentialUsage, GssFlags and GssStatus;
        // none declares a nested type; the libgssapi files are not behind an #if, so their types exist on every target
        // framework). No test calls a libgssapi DllImport: the behavior pins below construct only the managed buffers
        // (Marshal.AllocHGlobal/StringToHGlobalAnsi/FreeHGlobal), the mechanism and the second and third steps (over a fake
        // ISecurityContext); they never construct GssapiSecurityContext, GssapiSecurityCredential or GssapiServicePrincipalName,
        // never call SecurityContextFactory and never execute GssapiFirstSaslStep (it acquires a native credential).
        private static Type[] Task5Types() => new[]
        {
            typeof(GssCode), typeof(GssCredentialUsage), typeof(GssFlags), typeof(GssStatus), typeof(Oid), typeof(GssInputBuffer),
            typeof(GssOutputBuffer), typeof(GssapiSafeHandle), typeof(LibgssapiNativeMethods), typeof(Gss), typeof(GssapiServicePrincipalName),
            typeof(GssapiSecurityCredential), typeof(GssapiSecurityContext), typeof(SecurityContextFactory), typeof(GssapiFirstSaslStep),
            typeof(GssapiInitializeSaslStep), typeof(GssapiNegotiateSaslStep), typeof(GssapiSaslMechanism)
        };

        // the 3 ISaslStep implementers of Task 5
        private static Type[] Task5Steps() => new[]
        {
            typeof(GssapiFirstSaslStep), typeof(GssapiInitializeSaslStep), typeof(GssapiNegotiateSaslStep)
        };

        // the nullable reference positions: F15, the realm, the username (the authorization id) and the password through the
        // mechanism, the steps and SecurityContextFactory (a GSSAPI credential may carry no password, the realm is optional,
        // and the third step and SSPI's AuthIdentity test the authorization id for null), the realm of
        // GssapiServicePrincipalName.Create (tested with string.IsNullOrEmpty) and the password of GssapiSecurityCredential.Acquire
        // (tested for null; the one-argument overload passes null); F2, the mechanism copies the 1g speculative step and Try*
        // out; F1, the 3 steps copy the 1g ISaslStep inputs; F16, GssapiSecurityContext.Next copies the ISecurityContext
        // challenge (the first step passes null), and GssInputBuffer(byte[]) tests its array for null
        private static string[] Task5Nullable() => new[]
        {
            "GssapiSaslMechanism._password", "GssapiSaslMechanism._username", "GssapiSaslMechanism.Realm",
            "GssapiSaslMechanism..ctor(realm)", "GssapiSaslMechanism..ctor(username)", "GssapiSaslMechanism..ctor(password)",
            "GssapiSaslMechanism.CreateSpeculativeAuthenticationStep()", "GssapiSaslMechanism.TryHandleAuthenticationException(nextStep)",
            "GssapiFirstSaslStep._realm", "GssapiFirstSaslStep._username", "GssapiFirstSaslStep._password",
            "GssapiFirstSaslStep..ctor(realm)", "GssapiFirstSaslStep..ctor(username)", "GssapiFirstSaslStep..ctor(password)",
            "GssapiInitializeSaslStep._authorizationId", "GssapiInitializeSaslStep..ctor(authorizationId)",
            "GssapiNegotiateSaslStep._authorizationId", "GssapiNegotiateSaslStep..ctor(authorizationId)",
            "SecurityContextFactory.InitializeSecurityContext(realm)", "SecurityContextFactory.InitializeSecurityContext(authorizationId)",
            "SecurityContextFactory.InitializeSecurityContext(password)",
            "GssapiServicePrincipalName.Create(realm)", "GssapiSecurityCredential.Acquire/2(password)",
            "GssapiSecurityContext.Next(challenge)", "GssInputBuffer..ctor(inputBytes)",
            "GssapiFirstSaslStep.Execute(conversation)", "GssapiFirstSaslStep.Execute(bytesReceivedFromServer)",
            "GssapiFirstSaslStep.ExecuteAsync(conversation)", "GssapiFirstSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "GssapiInitializeSaslStep.Execute(conversation)", "GssapiInitializeSaslStep.Execute(bytesReceivedFromServer)",
            "GssapiInitializeSaslStep.ExecuteAsync(conversation)", "GssapiInitializeSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "GssapiNegotiateSaslStep.Execute(conversation)", "GssapiNegotiateSaslStep.Execute(bytesReceivedFromServer)",
            "GssapiNegotiateSaslStep.ExecuteAsync(conversation)", "GssapiNegotiateSaslStep.ExecuteAsync(bytesReceivedFromServer)"
        };

        [Fact]
        public void Task5_reflection_sweep()
        {
            var nullable = Task5Nullable();
            nullable.Should().HaveCount(37).And.OnlyHaveUniqueItems(); // F15 21 + F2 2 + F16 2 + F1 12

            var failures = new List<string>();
            var visited = SweepAll(Task5Types(), nullable, failures, arityKeyed: new[] { "GssapiSecurityCredential.Acquire" });

            // the only nested nullable positions: the Task<(byte[]? BytesToSendToServer, ISaslStep? NextStep)> elements of the
            // 3 ExecuteAsync results (the 1g ISaslStep shape; the Execute tuples are value types, compared by Task5_interface_parity)
            failures.Should().BeEquivalentTo(Task5Steps().SelectMany(t => new[] { $"{t.Name}.ExecuteAsync() nested Byte[] is Nullable", $"{t.Name}.ExecuteAsync() nested ISaslStep is Nullable" }));
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(107); // every reference position of the 18 types (independent of the annotations), counted by hand:
            // the 4 enums 0, Oid 1 (Create's array), GssInputBuffer 2, GssOutputBuffer 1, GssapiSafeHandle 0, NativeMethods 16 (the
            // library-name const and the 15 GssInputBuffer, GssOutputBuffer and handle parameters, out handles included), Gss 0,
            // GssapiServicePrincipalName 4, GssapiSecurityCredential 5, GssapiSecurityContext 10, SecurityContextFactory 6,
            // GssapiFirstSaslStep 15, GssapiInitializeSaslStep 9, GssapiNegotiateSaslStep 9, GssapiSaslMechanism 29 (6 const fields)
        }

        [Fact]
        public void Task5_pins()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            // F19: the one [NotNullWhen(true)] of Task 5, and no other flow attribute in the 15 files
            FlowAttributes(Methods(typeof(GssapiSaslMechanism), "TryHandleAuthenticationException").Single().GetParameters().Single(p => p.Name == "nextStep")).Should().Equal("NotNullWhenAttribute(True)");
            var flowAttributeCount = Task5Types()
                .SelectMany(t => t.GetMethods(flags).Cast<MethodBase>().Concat(t.GetConstructors(flags)))
                .SelectMany(m => m.GetParameters().Concat(m is MethodInfo mi ? new[] { mi.ReturnParameter } : Array.Empty<ParameterInfo>()))
                .Sum(p => FlowAttributes(p).Length);
            flowAttributeCount.Should().Be(1);

            // F15: the service name and the host name stay non-null (the default service name or a SERVICE_NAME value; the host is
            // checked with string.IsNullOrEmpty before the first step is created); the realm, username and password are optional
            AssertParameters(Methods(typeof(GssapiSaslMechanism), "Create").Single());
            Return(Methods(typeof(GssapiSaslMechanism), "Create").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(GssapiSaslMechanism).GetConstructors(flags).Single(), "realm", "username", "password");
            Property(typeof(GssapiSaslMechanism), "ServiceName").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(GssapiFirstSaslStep).GetConstructors(flags).Single(), "realm", "username", "password");
            AssertParameters(typeof(GssapiInitializeSaslStep).GetConstructors(flags).Single(), "authorizationId");
            AssertParameters(typeof(GssapiNegotiateSaslStep).GetConstructors(flags).Single(), "authorizationId");
            var initializeSecurityContext = Methods(typeof(SecurityContextFactory), "InitializeSecurityContext").Single();
            AssertParameters(initializeSecurityContext, "realm", "authorizationId", "password");
            Return(initializeSecurityContext).ReadState.Should().Be(NullabilityState.NotNull);

            // F18: the libgssapi helpers: the realm is optional; the credential's username is required (GssInputBuffer(string)
            // dereferences it: SecurityContextFactory's authorizationId! hybrid); the native out handles and the buffers' results
            // stay non-null (the marshaler always creates the out handle; ToByteArray always allocates)
            AssertParameters(Methods(typeof(GssapiServicePrincipalName), "Create").Single(), "realm");
            AssertParameters(Methods(typeof(GssapiSecurityCredential), "Acquire").Single(m => m.GetParameters().Length == 2), "password");
            AssertParameters(Methods(typeof(GssapiSecurityCredential), "Acquire").Single(m => m.GetParameters().Length == 1));
            foreach (var factory in Methods(typeof(GssapiServicePrincipalName), "Create").Concat(Methods(typeof(GssapiSecurityCredential), "Acquire")))
            {
                Return(factory).ReadState.Should().Be(NullabilityState.NotNull, factory.Name);
            }

            AssertParameters(typeof(GssInputBuffer).GetConstructor(new[] { typeof(string) }));
            AssertParameters(typeof(GssInputBuffer).GetConstructor(new[] { typeof(byte[]) }), "inputBytes");
            Return(Methods(typeof(GssOutputBuffer), "ToByteArray").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var method in typeof(LibgssapiNativeMethods).GetMethods(flags))
            {
                AssertParameters(method);
            }

            AssertParameters(typeof(GssapiSecurityContext).GetConstructors(flags).Single());
            Field(typeof(GssapiSecurityContext), "_credential").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(GssapiSecurityContext), "_servicePrincipalName").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task5_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            var execute = Methods(typeof(ISaslStep), "Execute").Single();
            Param(execute, "conversation").ReadState.Should().Be(NullabilityState.Nullable);
            GenericArgumentStates(Return(execute)).Should().Equal(NullabilityState.Nullable, NullabilityState.Nullable);
            Return(Methods(typeof(ISaslMechanism), "CreateSpeculativeAuthenticationStep").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(ISaslMechanism), "Initialize").Single(), "conversation").ReadState.Should().Be(NullabilityState.NotNull);
            FlowAttributes(Methods(typeof(ISaslMechanism), "TryHandleAuthenticationException").Single().GetParameters().Single(p => p.Name == "nextStep")).Should().Equal("NotNullWhenAttribute(True)");
            Return(Methods(typeof(ISecurityContext), "Next").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(ISecurityContext), "Next").Single(), "challenge").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Methods(typeof(ISecurityContext), "DecryptMessage").Single(), "encryptedBytes").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(ISecurityContext), "EncryptMessage").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            foreach (var step in Task5Steps())
            {
                AssertInterfaceParity(step, typeof(ISaslStep));
            }

            AssertInterfaceParity(typeof(GssapiSaslMechanism), typeof(ISaslMechanism));

            // F16: libgssapi's Next always returns the output token (GssOutputBuffer.ToByteArray allocates), narrower than the interface
            AssertInterfaceParityWithNarrowedResults(typeof(GssapiSecurityContext), typeof(ISecurityContext), "Next");
        }

        [Fact]
        public void Task5_async_twin_parity()
        {
            foreach (var step in Task5Steps())
            {
                AssertAsyncTwinParity(step).Should().Be(1, step.Name);
            }
        }

        [Fact]
        public void GssapiSaslMechanism_reads_the_optional_properties_and_does_not_speculate()
        {
            // F15: without properties the defaults apply; the mechanism neither speculates nor handles exceptions (F2)
            var mechanism = GssapiSaslMechanism.Create(new SaslContext { Mechanism = "GSSAPI", Identity = new MongoExternalIdentity("u"), MechanismProperties = null });
            mechanism.ServiceName.Should().Be("mongodb");
            mechanism.Realm.Should().BeNull();
            mechanism.CanonicalizeHostName.Should().BeFalse();
            mechanism.CreateSpeculativeAuthenticationStep().Should().BeNull();
            mechanism.DatabaseName.Should().Be("$external");
            mechanism.Name.Should().Be("GSSAPI");
            PrivateField(mechanism, "_username").Should().Be("u");
            PrivateField(mechanism, "_password").Should().BeNull();
            using var conversation = CreateSaslConversation();
            mechanism.TryHandleAuthenticationException(new MongoAuthenticationException(conversation.ConnectionId, "fake"), null, conversation, CreateConnectionDescription(), out var nextStep).Should().BeFalse();
            nextStep.Should().BeNull();

            var withProperties = GssapiSaslMechanism.Create(new SaslContext
            {
                Mechanism = "GSSAPI",
                Identity = new MongoExternalIdentity("u"),
                IdentityEvidence = new PasswordEvidence("fake"),
                MechanismProperties = new[] { new KeyValuePair<string, object>("SERVICE_NAME", "svc"), new KeyValuePair<string, object>("service_realm", "R"), new KeyValuePair<string, object>("CANONICALIZE_HOST_NAME", "true") }
            });
            withProperties.ServiceName.Should().Be("svc");
            withProperties.Realm.Should().Be("R");
            withProperties.CanonicalizeHostName.Should().BeTrue();
            PrivateField(withProperties, "_password").Should().NotBeNull();

            // F15/F21 pre-existing (recorded, not fixed): a boxed bool CANONICALIZE_HOST_NAME (as MongoClientSettings.FromUrl stores
            // it) throws InvalidCastException, and a null SERVICE_NAME value is accepted silently
            SaslContext Context(string key, object value) => new SaslContext { Mechanism = "GSSAPI", Identity = new MongoExternalIdentity("u"), MechanismProperties = new[] { new KeyValuePair<string, object>(key, value) } };
            Record.Exception(() => GssapiSaslMechanism.Create(Context("CANONICALIZE_HOST_NAME", true))).Should().BeOfType<InvalidCastException>();
            GssapiSaslMechanism.Create(Context("SERVICE_NAME", null)).ServiceName.Should().BeNull();
            Record.Exception(() => GssapiSaslMechanism.Create(Context("OTHER", "x"))).Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("properties");
            Record.Exception(() => GssapiSaslMechanism.Create(new SaslContext { Mechanism = "PLAIN", Identity = new MongoExternalIdentity("u") })).Should().BeOfType<InvalidOperationException>();

            // F3 exception half: without an identity the factory throws NullReferenceException, as before; F15: a username-less
            // identity is accepted (the username is optional all the way down to SecurityContextFactory)
            Record.Exception(() => GssapiSaslMechanism.Create(new SaslContext { Mechanism = "GSSAPI" })).Should().BeOfType<NullReferenceException>();
            PrivateField(GssapiSaslMechanism.Create(new SaslContext { Mechanism = "GSSAPI", Identity = new MongoX509Identity(null) }), "_username").Should().BeNull();
        }

        [Fact]
        public void GssapiSaslMechanism_Initialize_requires_a_host_name_and_only_stores_it_in_the_first_step()
        {
            // F15/F21: an end point without a host name (GetHostAndPort returns a null host) throws before any DNS or native call,
            // with the unchanged message and (pre-existing, recorded, not fixed) no inner exception
            var mechanism = new GssapiSaslMechanism("mongodb", false, null, null, null);
            var serverEndPoint = new DnsEndPoint("localhost", 27017);
            using (var unsupported = new SaslConversation(new ConnectionId(new ServerId(new ClusterId(), serverEndPoint)), new UnsupportedEndPoint()))
            {
                var exception = Record.Exception(() => mechanism.Initialize(unsupported, CreateConnectionDescription()));
                exception.Should().BeOfType<MongoAuthenticationException>().Which.Message.Should().Be("Only DnsEndPoint and IPEndPoint are supported for GSSAPI authentication.");
                ((MongoAuthenticationException)exception).ConnectionId.Should().BeSameAs(unsupported.ConnectionId);
                exception.InnerException.Should().BeNull();
            }

            // without CANONICALIZE_HOST_NAME the first step only stores its inputs (its constructor calls no native code)
            var withRealm = new GssapiSaslMechanism("svc", false, "R", "u", SecureStringHelper.ToSecureString("fake"));
            foreach (var (endPoint, host) in new (EndPoint, string)[] { (serverEndPoint, "localhost"), (new IPEndPoint(IPAddress.Loopback, 27017), "127.0.0.1") })
            {
                using var conversation = new SaslConversation(new ConnectionId(new ServerId(new ClusterId(), serverEndPoint)), endPoint);
                var firstStep = withRealm.Initialize(conversation, CreateConnectionDescription());
                firstStep.Should().BeOfType<GssapiFirstSaslStep>();
                PrivateField(firstStep, "_serviceName").Should().Be("svc");
                PrivateField(firstStep, "_hostname").Should().Be(host);
                PrivateField(firstStep, "_realm").Should().Be("R");
                PrivateField(firstStep, "_username").Should().Be("u");
                PrivateField(firstStep, "_password").Should().NotBeNull();
            }

            using var withoutCredentials = CreateSaslConversation();
            var anonymous = mechanism.Initialize(withoutCredentials, CreateConnectionDescription());
            PrivateField(anonymous, "_realm").Should().BeNull();
            PrivateField(anonymous, "_username").Should().BeNull();
            PrivateField(anonymous, "_password").Should().BeNull();
        }

        [Fact]
        public void GssapiInitializeSaslStep_passes_the_challenge_to_the_context_and_moves_on_once_it_is_initialized()
        {
            using var conversation = CreateSaslConversation();
            var serverBytes = new byte[] { 1, 2 };
            var context = new Mock<ISecurityContext>(MockBehavior.Strict);
            context.Setup(c => c.Next(serverBytes)).Returns((byte[])null);
            context.Setup(c => c.Next(null)).Returns(new byte[] { 3 });
            context.SetupGet(c => c.IsInitialized).Returns(false);
            var step = new GssapiInitializeSaslStep(context.Object, "u");

            // F16: a null token from the context is sent as an empty payload; null server bytes are passed on unchanged (F1:
            // the context's Next accepts null), and the step repeats until the context is initialized
            var (bytes, next) = step.Execute(conversation, serverBytes, CancellationToken.None);
            bytes.Should().BeEmpty();
            next.Should().BeOfType<GssapiInitializeSaslStep>();
            var (asyncBytes, asyncNext) = step.ExecuteAsync(conversation, null, CancellationToken.None).GetAwaiter().GetResult();
            asyncBytes.Should().Equal(3);
            asyncNext.Should().BeOfType<GssapiInitializeSaslStep>();
            context.SetupGet(c => c.IsInitialized).Returns(true);
            var negotiateStep = step.Execute(null, serverBytes, CancellationToken.None).NextStep;
            negotiateStep.Should().BeOfType<GssapiNegotiateSaslStep>();
            PrivateField(negotiateStep, "_authorizationId").Should().Be("u");

            // a GssapiException becomes a MongoAuthenticationException; F1 hybrid exception half: with a null conversation the
            // catch block throws NullReferenceException instead, as before
            var failure = new LibgssapiException("fake");
            context.Setup(c => c.Next(serverBytes)).Throws(failure);
            var exception = Record.Exception(() => step.Execute(conversation, serverBytes, CancellationToken.None));
            exception.Should().BeOfType<MongoAuthenticationException>().Which.Message.Should().Be("Unable to initialize security context");
            exception.InnerException.Should().BeSameAs(failure);
            Record.Exception(() => step.Execute(null, serverBytes, CancellationToken.None)).Should().BeOfType<NullReferenceException>();
        }

        [Fact]
        public void GssapiNegotiateSaslStep_checks_the_server_message_and_sends_the_security_layer_with_the_optional_authorization_id()
        {
            using var conversation = CreateSaslConversation();
            var serverBytes = new byte[] { 9, 9 };
            var context = new Mock<ISecurityContext>(MockBehavior.Strict);
            var decrypted = new List<byte[]>();
            var plainTexts = new List<byte[]>();
            context.Setup(c => c.DecryptMessage(0, It.IsAny<byte[]>())).Callback<int, byte[]>((_, b) => decrypted.Add(b)).Returns(new byte[] { 1, 0, 0, 0 });
            context.Setup(c => c.EncryptMessage(It.IsAny<byte[]>())).Callback<byte[]>(b => plainTexts.Add(b)).Returns(new byte[] { 7, 7 });

            // the security-layer message is 0x1 0x0 0x0 0x0 (NO_PROTECTION) followed by the UTF-8 authorization id, if any; the
            // conversation is read only when the context fails
            var (bytes, next) = new GssapiNegotiateSaslStep(context.Object, "u").Execute(null, serverBytes, CancellationToken.None);
            bytes.Should().Equal(7, 7);
            next.Should().BeNull();
            var (asyncBytes, asyncNext) = new GssapiNegotiateSaslStep(context.Object, null).ExecuteAsync(conversation, serverBytes, CancellationToken.None).GetAwaiter().GetResult();
            asyncBytes.Should().Equal(7, 7);
            asyncNext.Should().BeNull();
            decrypted.Should().HaveCount(2).And.OnlyContain(b => ReferenceEquals(b, serverBytes));
            plainTexts.Should().HaveCount(2);
            plainTexts[0].Should().Equal(1, 0, 0, 0, (byte)'u');
            plainTexts[1].Should().Equal(1, 0, 0, 0);

            // F1 hybrid exception half: null server bytes reach DecryptMessage unchanged, as before
            new GssapiNegotiateSaslStep(context.Object, "u").Execute(conversation, null, CancellationToken.None);
            decrypted.Last().Should().BeNull();

            // a GssapiException becomes a MongoAuthenticationException; with a null conversation the catch blocks throw
            // NullReferenceException instead, as before (F1 hybrid exception halves)
            var failure = new LibgssapiException("fake");
            context.Setup(c => c.EncryptMessage(It.IsAny<byte[]>())).Throws(failure);
            var step = new GssapiNegotiateSaslStep(context.Object, "u");
            var encryptException = Record.Exception(() => step.Execute(conversation, serverBytes, CancellationToken.None));
            encryptException.Should().BeOfType<MongoAuthenticationException>().Which.Message.Should().Be("Unable to encrypt message.");
            encryptException.InnerException.Should().BeSameAs(failure);
            Record.Exception(() => step.Execute(null, serverBytes, CancellationToken.None)).Should().BeOfType<NullReferenceException>();
            context.Setup(c => c.DecryptMessage(0, It.IsAny<byte[]>())).Throws(failure);
            var decryptException = Record.Exception(() => step.Execute(conversation, serverBytes, CancellationToken.None));
            decryptException.Should().BeOfType<MongoAuthenticationException>().Which.Message.Should().Be("Unable to decrypt message.");
            decryptException.InnerException.Should().BeSameAs(failure);
            Record.Exception(() => step.Execute(null, serverBytes, CancellationToken.None)).Should().BeOfType<NullReferenceException>();
        }

        [Fact]
        public void GssInputBuffer_and_GssOutputBuffer_handle_empty_buffers_without_native_calls()
        {
            // F16: a null array gives an empty input buffer that disposes cleanly
            var empty = new GssInputBuffer((byte[])null);
            PrivateField(empty, "_length").Should().Be((nuint)0);
            PrivateField(empty, "_value").Should().Be(IntPtr.Zero);
            empty.Dispose();
            empty.Dispose();

            var bytes = new GssInputBuffer(new byte[] { 1, 2, 3 });
            PrivateField(bytes, "_length").Should().Be((nuint)3);
            PrivateField(bytes, "_value").Should().NotBe(IntPtr.Zero);
            bytes.Dispose();
            PrivateField(bytes, "_value").Should().Be(IntPtr.Zero);

            var text = new GssInputBuffer("ab");
            PrivateField(text, "_length").Should().Be((nuint)2);
            text.Dispose();
            PrivateField(text, "_value").Should().Be(IntPtr.Zero);

            // F15: the string constructor dereferences its input, so a null username reaching GssapiSecurityCredential.Acquire
            // throws NullReferenceException (SecurityContextFactory's authorizationId! hybrid), as before
            Record.Exception(() => new GssInputBuffer((string)null)).Should().BeOfType<NullReferenceException>();

            // an output buffer that libgssapi never filled reads as an empty (non-null) array and releases nothing
            using var output = new GssOutputBuffer();
            output.Value.Should().Be(IntPtr.Zero);
            output.ToByteArray().Should().NotBeNull().And.BeEmpty();

            // Gss.ThrowIfError reads no status text (no native call) for a complete or continue-needed status without a minor status
            Gss.ThrowIfError((uint)GssStatus.GSS_S_COMPLETE, 0);
            Gss.ThrowIfError((uint)GssStatus.GSS_S_CONTINUE_NEEDED, 0);
        }
    }
}
#endif
