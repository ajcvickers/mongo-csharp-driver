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
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Clusters.ServerSelectors;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.ConnectionPools;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Helpers;
using MongoDB.Driver.Core.Logging;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests.Core
{
    // Contract tests for the nullable rollout of the Driver's internal Core/Connections, Core/Servers and Core/Clusters
    // types (Pass 2c): annotations that encode a deliberate decision must be visible through reflection. Every type here
    // is internal (reached through the test project's InternalsVisibleTo, or through BindingFlags.NonPublic for private
    // members). These tests never connect to a server, never open a socket or a connection, start no thread,
    // dispose every timer they create (HeartbeatDelay),
    // never replace ClientDocumentHelper's static providers and register nothing globally.
    public class NullableInternalTopologyContractTests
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
                    CheckPosition(s_context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable, checkWriteState: property.SetMethod != null);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum && !IsGenerated(f)))
                {
                    CheckPosition(s_context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable);
                }

                var methods = type.GetMethods(flags).Where(m => !IsGenerated(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(flags).Where(c => !IsGenerated(c))))
                {
                    var name = arityKeyed != null && arityKeyed.Contains($"{type.Name}.{method.Name}") ? $"{method.Name}/{method.GetParameters().Length}" : method.Name;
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
        // "Method(parameter)", are the deliberate exceptions: Nullable on the implementer and NotNull on the interface (a
        // nullable field-like event implementing a non-null interface event, C7; the compiler accepts the wider parameter).
        private static void AssertInterfaceParity(Type implementer, Type @interface, params string[] widenedParameters)
        {
            var map = implementer.GetInterfaceMap(@interface);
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
                    if (!interfaceMethod.ReturnType.IsValueType)
                    {
                        actual.ReadState.Should().Be(expected.ReadState, $"{implementer.Name}.{targetMethod.Name} return vs {@interface.Name}");
                    }

                    GenericArgumentStates(actual).Should().Equal(GenericArgumentStates(expected), $"{implementer.Name}.{targetMethod.Name} return type arguments vs {@interface.Name}");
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
        }

        // ---- Task 1: Core/Connections contracts, client metadata and handshake helpers ----

        // every type declared in the 9 Task 1 files (IConnection.cs also declares IConnectionHandle, and
        // IConnectionInitializer.cs declares ConnectionInitializerContext)
        private static readonly Type[] s_task1Types =
        {
            typeof(IConnection), typeof(IConnectionHandle), typeof(IConnectionFactory), typeof(IConnectionInitializer),
            typeof(ConnectionInitializerContext), typeof(ConnectionDescriptionExtensions), typeof(KeepAliveValues),
            typeof(ClientMetadata), typeof(ClientDocumentHelper), typeof(HelloHelper), typeof(ConnectionInitializer)
        };

        // the nullable reference positions: C1 (a connection has no description until Open completes, and IsInitialized
        // accepts that), the message encoder settings (the hello and getLastError protocols pass null; Task 2 Ruling,
        // review finding I1), the optional authenticator (null without a credential), C9 (no Stable API declared, no topology
        // version outside streaming hello, ClientMetadata's optional application name and library info), C5 (the
        // environment-variable helpers), the nullable optional inputs that the ClientDocumentHelper bodies test, and the
        // client document itself, which is null when the 512-byte truncation cannot shrink it enough (the hello then
        // carries no "client" element)
        private static readonly string[] s_task1Nullable =
        {
            "IConnection.Description",
            "IConnection.ReceiveMessage(messageEncoderSettings)", "IConnection.ReceiveMessageAsync(messageEncoderSettings)",
            "IConnection.SendMessage(messageEncoderSettings)", "IConnection.SendMessageAsync(messageEncoderSettings)",
            "ConnectionInitializerContext.Authenticator", "ConnectionInitializerContext..ctor(authenticator)",
            "ConnectionDescriptionExtensions.IsInitialized(description)",
            "ClientMetadata._applicationName", "ClientMetadata._clientDocument",
            "ClientMetadata..ctor(applicationName)", "ClientMetadata..ctor(libraryInfo)", "ClientMetadata.GetClientDocument()",
            "ClientDocumentHelper.CreateClientDocument()", // both overloads
            "ClientDocumentHelper.CreateClientDocument(applicationName)", // both overloads
            "ClientDocumentHelper.CreateClientDocument(libraryInfos)", // both overloads
            "ClientDocumentHelper.CreateClientDocument(envDocument)",
            "ClientDocumentHelper.CreateEnvDocument()",
            "ClientDocumentHelper.CreateOSDocument(architecture)", "ClientDocumentHelper.CreateOSDocument(osVersion)",
            "ClientDocumentHelper.RemoveOneOptionalField()",
            "ClientDocumentHelper.RemoveOptionalFieldsUntilDocumentIsLessThan512Bytes()",
            "ClientDocumentHelper.RemoveOptionalFieldsUntilDocumentIsLessThan512Bytes(clientDocument)",
            "ClientDocumentHelper.AppendLibraryInfosToDriverDocument(libraryInfos)",
            "ClientDocumentHelper.AppendLibraryPlatformsToPlatformString(libraryInfos)",
            "ClientDocumentHelper.GetAgent()", "ClientDocumentHelper.GetNormalizedEnvironmentVariable()",
            "ClientDocumentHelper.TryGetType(type)",
            "HelloHelper.AddClientDocumentToCommand(clientDocument)",
            "HelloHelper.CreateCommand(serverApi)", "HelloHelper.CreateCommand(topologyVersion)",
            "HelloHelper.CustomizeCommand(authenticator)", "HelloHelper.CreateProtocol(serverApi)",
            "ConnectionInitializer._serverApi", "ConnectionInitializer..ctor(serverApi)",
            "ConnectionInitializer.CreateGetLastErrorProtocol(serverApi)",
            "ConnectionInitializer.CreateInitialHelloCommand(authenticator)", "ConnectionInitializer.CreateAuthenticator()"
        };

        // C5: the cached environment document is null outside FaaS and AI-agent environments
        private static readonly string[] s_task1NullableNested =
        {
            "ClientDocumentHelper.s_envDocument nested BsonDocument is Nullable"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(s_task1Types, s_task1Nullable, failures);

            failures.Should().BeEquivalentTo(s_task1NullableNested);
            s_task1Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task1Nullable.Contains(key)).Should().HaveCount(s_task1Nullable.Length + 3); // three CreateClientDocument keys twice
            visited.Should().HaveCount(162); // every reference position of the 11 types (independent of the annotations), counted by hand:
            // IConnection 24, IConnectionHandle 1, IConnectionFactory 4, IConnectionInitializer 14, ConnectionInitializerContext 4,
            // ConnectionDescriptionExtensions 1, KeepAliveValues 1, ClientMetadata 8, ClientDocumentHelper 49 (7 fields, 42 method
            // positions), HelloHelper 24, ConnectionInitializer 32
        }

        [Fact]
        public void Task1_pins()
        {
            // C1: no description until Open completes; the other connection members are non-null
            Property(typeof(IConnection), "Description").ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { "ConnectionId", "EndPoint", "Settings" })
            {
                Property(typeof(IConnection), name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            AssertParameters(Methods(typeof(IConnection), "CompleteCommandActivityWithException").Single()); // callers pass the caught exception
            foreach (var name in new[] { "ReceiveMessage", "ReceiveMessageAsync", "SendMessage", "SendMessageAsync" })
            {
                AssertParameters(Methods(typeof(IConnection), name).Single(), "messageEncoderSettings"); // Task 2 Ruling (I1)
            }

            Return(Methods(typeof(IConnectionHandle), "Fork").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(ConnectionDescriptionExtensions), "IsInitialized").Single(), "description");

            // the optional authenticator; the description is guarded
            Property(typeof(ConnectionInitializerContext), "Authenticator").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(ConnectionInitializerContext), "Description").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(ConnectionInitializerContext).GetConstructors().Single(), "authenticator");
            foreach (var method in typeof(IConnectionInitializer).GetMethods())
            {
                AssertParameters(method);
                var result = Return(method);
                (method.ReturnType.IsGenericType ? result.GenericTypeArguments.Single() : result).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
            }

            // C9: ClientMetadata's optional application name and library info; Append is guarded; the client document is
            // null when the truncation cannot shrink it below 512 bytes
            AssertParameters(typeof(ClientMetadata).GetConstructors().Single(), "applicationName", "libraryInfo");
            AssertParameters(Methods(typeof(ClientMetadata), "Append").Single());
            Return(Methods(typeof(ClientMetadata), "GetClientDocument").Single()).ReadState.Should().Be(NullabilityState.Nullable);

            // C10: the six static fields stay non-null through [MemberNotNull] on Initialize (called by the static constructor);
            // six single-member attributes, because the params string[] constructor is not CLS-compliant (CS3016)
            var initialize = Methods(typeof(ClientDocumentHelper), "Initialize").Single();
            initialize.CustomAttributes.Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis")
                .Select(a => a.AttributeType.Name + "(" + string.Join(",", a.ConstructorArguments.Select(c => c.Value)) + ")")
                .Should().BeEquivalentTo(
                    "MemberNotNullAttribute(s_driverDocument)", "MemberNotNullAttribute(s_envDocument)", "MemberNotNullAttribute(s_osDocument)",
                    "MemberNotNullAttribute(s_platformString)", "MemberNotNullAttribute(s_environmentVariableProvider)", "MemberNotNullAttribute(s_fileSystemProvider)");
            foreach (var name in new[] { "s_driverDocument", "s_envDocument", "s_osDocument", "s_platformString", "s_environmentVariableProvider", "s_fileSystemProvider" })
            {
                Field(typeof(ClientDocumentHelper), name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            GenericArgumentStates(Field(typeof(ClientDocumentHelper), "s_envDocument")).Should().Equal(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(ClientDocumentHelper), "SetEnvironmentVariableProvider").Single()); // test seams (row 80)
            AssertParameters(Methods(typeof(ClientDocumentHelper), "SetFileSystemProvider").Single());

            // the client document builders: nullable optional inputs, nullable results (the 512-byte truncation)
            foreach (var createClientDocument in Methods(typeof(ClientDocumentHelper), "CreateClientDocument"))
            {
                AssertParameters(createClientDocument, createClientDocument.GetParameters().Length == 2
                    ? new[] { "applicationName", "libraryInfos" }
                    : new[] { "applicationName", "envDocument", "libraryInfos" });
                Return(createClientDocument).ReadState.Should().Be(NullabilityState.Nullable);
            }

            AssertParameters(Methods(typeof(ClientDocumentHelper), "CreateOSDocument").Single(m => m.GetParameters().Length == 4), "architecture", "osVersion");
            Return(Methods(typeof(ClientDocumentHelper), "CreateEnvDocument").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(ClientDocumentHelper), "RemoveOneOptionalField").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(ClientDocumentHelper), "RemoveOneOptionalField").Single());
            var removeUntil = Methods(typeof(ClientDocumentHelper), "RemoveOptionalFieldsUntilDocumentIsLessThan512Bytes").Single();
            AssertParameters(removeUntil, "clientDocument");
            Return(removeUntil).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(ClientDocumentHelper), "GetPlatformString").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // the C5 environment-variable helpers (GetAgent and GetNormalizedEnvironmentVariable, and the CreateEnvDocument
            // local functions, which the sweep skips); TruncateToUtf8ByteCount is non-null in and out
            Return(Methods(typeof(ClientDocumentHelper), "GetAgent").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            var getNormalized = Methods(typeof(ClientDocumentHelper), "GetNormalizedEnvironmentVariable").Single();
            Return(getNormalized).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(getNormalized);
            var truncate = Methods(typeof(ClientDocumentHelper), "TruncateToUtf8ByteCount").Single();
            Return(truncate).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(truncate);
            var localFunctions = typeof(ClientDocumentHelper).GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.Name.Contains(">g__"))
                .ToDictionary(m => m.Name.Substring(m.Name.IndexOf(">g__", StringComparison.Ordinal) + 4).Split('|')[0]);
            localFunctions.Keys.Should().BeEquivalentTo("GetName", "GetRegion", "GetMemoryMb", "GetTimeoutSec", "GetContainerDocument", "GetIntValue", "TryRemoveElement", "TryRemoveAllElementsExcept");
            Return(localFunctions["GetName"]).ReadState.Should().Be(NullabilityState.Nullable);
            Return(localFunctions["GetRegion"]).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(localFunctions["GetRegion"], "name");
            AssertParameters(localFunctions["GetMemoryMb"], "name"); // an AI-agent-only environment has no FaaS name
            AssertParameters(localFunctions["GetTimeoutSec"], "name");
            Return(localFunctions["GetContainerDocument"]).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(localFunctions["GetIntValue"]);
            AssertParameters(localFunctions["TryRemoveElement"]);
            AssertParameters(localFunctions["TryRemoveAllElementsExcept"]);

            // the Try* rule on the private type probe; GetAssemblyVersion stays string (MongoTelemetry stores it in a string field)
            var tryGetType = Methods(typeof(ClientDocumentHelper), "TryGetType").Single();
            AssertParameters(tryGetType, "type");
            FlowAttributes(tryGetType.GetParameters().Single(p => p.Name == "type")).Should().Equal("NotNullWhenAttribute(True)");
            var getAssemblyVersion = Methods(typeof(ClientDocumentHelper), "GetAssemblyVersion").Single();
            Return(getAssemblyVersion).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(getAssemblyVersion);

            // HelloHelper (C9): no Stable API declared, no topology version outside streaming hello, no authenticator
            // without a credential; the client document may be absent (see GetClientDocument)
            AssertParameters(Methods(typeof(HelloHelper), "CreateCommand").Single(), "serverApi", "topologyVersion");
            AssertParameters(Methods(typeof(HelloHelper), "CreateProtocol").Single(), "serverApi");
            AssertParameters(Methods(typeof(HelloHelper), "CustomizeCommand").Single(), "authenticator");
            AssertParameters(Methods(typeof(HelloHelper), "AddClientDocumentToCommand").Single(), "clientDocument");
            AssertParameters(Methods(typeof(HelloHelper), "AddCompressorsToCommand").Single());
            foreach (var name in new[] { "AddClientDocumentToCommand", "AddCompressorsToCommand", "CreateCommand", "CustomizeCommand", "CreateProtocol", "GetResult" })
            {
                Return(Methods(typeof(HelloHelper), name).Single()).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            Return(Methods(typeof(HelloHelper), "GetResultAsync").Single()).GenericTypeArguments.Single().ReadState.Should().Be(NullabilityState.NotNull);

            // ConnectionInitializer: ServerApi? (C9) and the private IAuthenticator? positions; the collaborators are guarded
            Field(typeof(ConnectionInitializer), "_serverApi").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(typeof(ConnectionInitializer).GetConstructors().Single(), "serverApi");
            AssertParameters(Methods(typeof(ConnectionInitializer), "CreateGetLastErrorProtocol").Single(), "serverApi");
            AssertParameters(Methods(typeof(ConnectionInitializer), "CreateInitialHelloCommand").Single(), "authenticator");
            Return(Methods(typeof(ConnectionInitializer), "CreateAuthenticator").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var updateConnectionId in Methods(typeof(ConnectionInitializer), "UpdateConnectionIdWithServerValue"))
            {
                AssertParameters(updateConnectionId);
                Return(updateConnectionId).ReadState.Should().Be(NullabilityState.NotNull);
            }
        }

        [Fact]
        public void Task1_interface_parity()
        {
            AssertInterfaceParity(typeof(ConnectionInitializer), typeof(IConnectionInitializer));

            // C1: the 2b pooled handles already declare ConnectionDescription? (B8), so they now match IConnection
            var acquiredConnectionType = typeof(ExclusiveConnectionPool).GetNestedType("AcquiredConnection", BindingFlags.NonPublic);
            AssertInterfaceParity(typeof(ExclusiveConnectionPool.PooledConnection), typeof(IConnection));
            AssertInterfaceParity(acquiredConnectionType, typeof(IConnection));
            AssertInterfaceParity(acquiredConnectionType, typeof(IConnectionHandle));
        }

        [Fact]
        public void ConnectionDescriptionExtensions_IsInitialized_is_false_for_a_null_description()
        {
            ((ConnectionDescription)null).IsInitialized().Should().BeFalse();
        }

        [Fact]
        public void ClientMetadata_without_application_name_or_library_info_builds_a_client_document_without_application()
        {
            var clientDocument = new ClientMetadata(null, null).GetClientDocument();

            clientDocument.Should().NotBeNull();
            clientDocument.Contains("application").Should().BeFalse();
            clientDocument.Contains("driver").Should().BeTrue();
            clientDocument.Contains("os").Should().BeTrue();
            clientDocument.Contains("platform").Should().BeTrue();
        }

        [Fact]
        public void HelloHelper_CreateCommand_accepts_a_null_server_api_and_topology_version()
        {
            var legacy = HelloHelper.CreateCommand(null);
            legacy.GetElement(0).Name.Should().Be(OppressiveLanguageConstants.LegacyHelloCommandName);
            legacy.Contains("topologyVersion").Should().BeFalse();
            legacy.Contains("maxAwaitTimeMS").Should().BeFalse();

            HelloHelper.CreateCommand(new ServerApi(ServerApiVersion.V1)).GetElement(0).Name.Should().Be("hello");

            var topologyVersion = new TopologyVersion(ObjectId.GenerateNewId(), 1);
            var streaming = HelloHelper.CreateCommand(null, topologyVersion: topologyVersion, maxAwaitTime: TimeSpan.FromSeconds(1));
            streaming["topologyVersion"].Should().Be(topologyVersion.ToBsonDocument());
            streaming["maxAwaitTimeMS"].Should().Be(new BsonInt64(1000));
        }

        [Fact]
        public void HelloHelper_CustomizeCommand_and_AddClientDocumentToCommand_accept_null()
        {
            var command = new BsonDocument("hello", 1);

            HelloHelper.CustomizeCommand(null, command, null).Should().BeSameAs(command); // the operation context is unused without an authenticator
            HelloHelper.AddClientDocumentToCommand(command, null).Should().BeSameAs(command);
            command.Contains("client").Should().BeFalse();
        }

        [Fact]
        public void ConnectionInitializerContext_accepts_a_null_authenticator_and_guards_the_description()
        {
            var serverId = new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017));
            var description = new ConnectionDescription(new ConnectionId(serverId), new HelloResult(new BsonDocument()));

            new ConnectionInitializerContext(description, null).Authenticator.Should().BeNull();
            var exception = Record.Exception(() => new ConnectionInitializerContext(null, null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("description");
        }

        [Fact]
        public void ClientDocumentHelper_pure_builders_omit_absent_optional_fields()
        {
            var osDocument = ClientDocumentHelper.CreateOSDocument("Linux", "n", null, null);
            osDocument.Contains("architecture").Should().BeFalse();
            osDocument.Contains("version").Should().BeFalse();

            var driverDocument = new BsonDocument { { "name", "d" }, { "version", "1" } };
            var clientDocument = ClientDocumentHelper.CreateClientDocument(null, driverDocument, osDocument, "p", null, null);
            clientDocument.Contains("application").Should().BeFalse();
            clientDocument.Contains("env").Should().BeFalse();
            clientDocument["platform"].Should().Be(new BsonString("p"));

            var version = ClientDocumentHelper.GetAssemblyVersion(typeof(MongoClient).Assembly);
            version.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public void ClientDocumentHelper_returns_null_when_the_client_document_cannot_be_truncated_below_512_bytes()
        {
            // the driver and application elements are never removed, so an oversized driver name leaves nothing to drop
            var driverDocument = new BsonDocument { { "name", new string('d', 600) }, { "version", "1" } };
            var osDocument = ClientDocumentHelper.CreateOSDocument("Linux", "n", "x86_64", "1.0");

            ClientDocumentHelper.CreateClientDocument("app", driverDocument, osDocument, "p", null, null).Should().BeNull();
            ClientDocumentHelper.RemoveOptionalFieldsUntilDocumentIsLessThan512Bytes(null).Should().BeNull();
        }

        // ---- Task 2: stream factories, command event helper and BinaryConnection ----

        private const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static Type Nested(Type type, string name)
        {
            var nested = type.GetNestedType(name, BindingFlags.NonPublic);
            nested.Should().NotBeNull($"{type.Name}.{name} should exist");
            return nested;
        }

        // every type declared in the 6 Task 2 files, the private nested helpers included
        private static Type[] Task2Types() => new[]
        {
            typeof(Socks5Helper), typeof(Socks5ProxyStreamFactory),
            typeof(TcpStreamFactory), Nested(typeof(TcpStreamFactory), "PreferredAddressFamilyComparer"),
            typeof(CommandEventHelper), Nested(typeof(CommandEventHelper), "CommandState"), Nested(typeof(CommandEventHelper), "ExpectedResponseType"),
            typeof(BinaryConnection), Nested(typeof(BinaryConnection), "OpenConnectionHelper"), Nested(typeof(BinaryConnection), "ReceiveMessageHelper"),
            Nested(typeof(BinaryConnection), "SendMessageHelper"), Nested(typeof(BinaryConnection), "State"),
            typeof(BinaryConnectionFactory)
        };

        // the nullable reference positions: C1 (no description until Open completes), the state that Open assigns
        // (stream, initializer context, open task), C2/C9 (no logger factory when logging is not configured, no tracing
        // options, no Stable API declared), the exceptions WrapExceptionIfRequired does not wrap, the helpers' stopwatches
        // (started by the first helper call, not the constructor), the command state dictionary and activity (created on
        // demand), the optional reply and session id, the BCL IComparer<T> shape, and the message encoder settings that
        // IConnection now takes as MessageEncoderSettings? (Ruling, review finding I1: the hello and getLastError protocols pass null)
        private static readonly string[] s_task2Nullable =
        {
            "BinaryConnection._connectionInitializerContext", "BinaryConnection._description", "BinaryConnection._openTask", "BinaryConnection._stream",
            "BinaryConnection.Description",
            "BinaryConnection..ctor(loggerFactory)", "BinaryConnection..ctor(tracingOptions)",
            "BinaryConnection.WrapExceptionIfRequired()", "BinaryConnection.AddBackpressureErrorLabelsIfRequired(exception)",
            "OpenConnectionHelper._stopwatch", "ReceiveMessageHelper._stopwatch", "SendMessageHelper._networkStopwatch",
            "BinaryConnectionFactory._loggerFactory", "BinaryConnectionFactory._tracingOptions",
            "BinaryConnectionFactory..ctor(serverApi)", "BinaryConnectionFactory..ctor(loggerFactory)", "BinaryConnectionFactory..ctor(tracingOptions)",
            "CommandEventHelper._state", "CommandEventHelper._currentCommandActivity", "CommandEventHelper..ctor(tracingOptions)",
            "CommandEventHelper.CompleteCommandActivityWithSuccess(reply)", "CommandEventHelper.TrackCommandState(sessionId)",
            "BinaryConnection.ReceiveMessage(messageEncoderSettings)", "BinaryConnection.ReceiveMessageAsync(messageEncoderSettings)",
            "BinaryConnection.SendMessage(messageEncoderSettings)", "BinaryConnection.SendMessageAsync(messageEncoderSettings)",
            "BinaryConnection.CompressMessage(messageEncoderSettings)", // both overloads
            "ReceiveMessageHelper._messageEncoderSettings", "ReceiveMessageHelper..ctor(messageEncoderSettings)",
            "SendMessageHelper._messageEncoderSettings", "SendMessageHelper..ctor(messageEncoderSettings)",
            "CommandEventHelper.BeforeSending(encoderSettings)", "CommandEventHelper.AfterReceiving(encoderSettings)",
            "CommandEventHelper.ProcessCommandResponseMessage(encoderSettings)",
            "PreferredAddressFamilyComparer.Compare(x)", "PreferredAddressFamilyComparer.Compare(y)"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task2Types(), s_task2Nullable, failures);

            failures.Should().BeEmpty();
            s_task2Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task2Nullable.Contains(key)).Should().HaveCount(s_task2Nullable.Length + 1); // CompressMessage(messageEncoderSettings) twice
            visited.Should().HaveCount(222); // every reference position of the 13 types (independent of the annotations), counted by hand:
            // Socks5Helper 19, Socks5ProxyStreamFactory 8, TcpStreamFactory 20, PreferredAddressFamilyComparer 2, CommandEventHelper 45
            // (3 fields, 42 method positions), CommandState 3, ExpectedResponseType 0, BinaryConnection 77 (14 fields, 4 properties,
            // 59 method positions), OpenConnectionHelper 4, ReceiveMessageHelper 14, SendMessageHelper 13, State 0, BinaryConnectionFactory 17
        }

        [Fact]
        public void Task2_pins()
        {
            // C1 and the state Open assigns; the handshake collaborators are guarded
            Property(typeof(BinaryConnection), "Description").ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { "_description", "_stream", "_connectionInitializerContext", "_openTask" })
            {
                Field(typeof(BinaryConnection), name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            AssertParameters(typeof(BinaryConnection).GetConstructors().Single(), "loggerFactory", "tracingOptions");
            Return(Methods(typeof(BinaryConnection), "WrapExceptionIfRequired").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(BinaryConnection), "AddBackpressureErrorLabelsIfRequired").Single(), "exception");

            // EncodeMessage resets its out parameter to null first and assigns the sent message before every normal return
            var encodeMessage = Methods(Nested(typeof(BinaryConnection), "SendMessageHelper"), "EncodeMessage").Single();
            var sentMessage = encodeMessage.GetParameters().Single(p => p.Name == "sentMessage");
            FlowAttributes(sentMessage).Should().Equal("NotNullAttribute()");
            s_context.Create(sentMessage).WriteState.Should().Be(NullabilityState.Nullable);
            s_context.Create(sentMessage).ReadState.Should().Be(NullabilityState.NotNull);

            // C2/C9 on the factory
            AssertParameters(typeof(BinaryConnectionFactory).GetConstructors().Single(), "serverApi", "loggerFactory", "tracingOptions");
            Field(typeof(BinaryConnectionFactory), "_loggerFactory").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(BinaryConnectionFactory), "_tracingOptions").ReadState.Should().Be(NullabilityState.Nullable);
            var createConnection = Methods(typeof(BinaryConnectionFactory), "CreateConnection").Single();
            AssertParameters(createConnection);
            Return(createConnection).ReadState.Should().Be(NullabilityState.NotNull);

            // CommandEventHelper: on-demand state and activity, optional tracing options and reply; the command state's
            // fields are set by its only creator (TrackCommandState's object initializer); the redaction input is non-null
            AssertParameters(typeof(CommandEventHelper).GetConstructors().Single(), "tracingOptions");
            Field(typeof(CommandEventHelper), "_state").ReadState.Should().Be(NullabilityState.Nullable);
            GenericArgumentStates(Field(typeof(CommandEventHelper), "_state")).Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull);
            Field(typeof(CommandEventHelper), "_currentCommandActivity").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(CommandEventHelper), "CompleteCommandActivityWithSuccess").Single(), "reply");
            AssertParameters(Methods(typeof(CommandEventHelper), "TrackCommandState").Single(), "sessionId");
            AssertParameters(Methods(typeof(CommandEventHelper), "ShouldRedactCommand").Single());
            foreach (var name in new[] { "CommandName", "Stopwatch", "QueryNamespace" })
            {
                Field(Nested(typeof(CommandEventHelper), "CommandState"), name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            // the stream factories keep IStreamFactory's non-null shapes; the SOCKS5 helpers are non-null in and out
            foreach (var type in new[] { typeof(TcpStreamFactory), typeof(Socks5ProxyStreamFactory) })
            {
                foreach (var name in new[] { "CreateStream", "CreateStreamAsync" })
                {
                    var method = Methods(type, name).Single();
                    AssertParameters(method);
                    var result = Return(method);
                    (method.ReturnType.IsGenericType ? result.GenericTypeArguments.Single() : result).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{name}");
                }
            }

            foreach (var method in typeof(Socks5Helper).GetMethods(AllDeclared))
            {
                AssertParameters(method);
            }

            AssertParameters(Methods(Nested(typeof(TcpStreamFactory), "PreferredAddressFamilyComparer"), "Compare").Single(), "x", "y");
        }

        [Fact]
        public void Task2_interface_parity()
        {
            AssertInterfaceParity(typeof(BinaryConnection), typeof(IConnection));
            AssertInterfaceParity(typeof(BinaryConnectionFactory), typeof(IConnectionFactory));
            AssertInterfaceParity(typeof(TcpStreamFactory), typeof(IStreamFactory));
            AssertInterfaceParity(typeof(Socks5ProxyStreamFactory), typeof(IStreamFactory));
            AssertInterfaceParity(Nested(typeof(TcpStreamFactory), "PreferredAddressFamilyComparer"), typeof(IComparer<EndPoint>));
        }

        [Fact]
        public void BinaryConnectionFactory_accepts_null_collaborators_and_creates_a_connection_without_a_description()
        {
            var factory = new BinaryConnectionFactory(new ConnectionSettings(), new TcpStreamFactory(), new EventAggregator(), null, new ClientMetadata(null, null), null, null, TimeSpan.Zero, TimeSpan.Zero);
            var serverId = new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017));

            var connection = factory.CreateConnection(serverId, serverId.EndPoint); // never opened: no socket
            try
            {
                connection.Should().BeOfType<BinaryConnection>();
                connection.Description.Should().BeNull();
            }
            finally
            {
                connection.Dispose();
            }
        }

        [Fact]
        public void CommandEventHelper_accepts_null_tracing_options_and_redacts_authentication_commands()
        {
            var helper = new CommandEventHelper(EventLogger<LogCategories.Command>.Empty, null);
            helper.ShouldCallConnectionFailed.Should().BeFalse(); // no command state without subscribers or listeners
            helper.EnsureCommandActivityCompleted(); // no activity: nothing to complete

            var shouldRedactCommand = typeof(CommandEventHelper).GetMethod("ShouldRedactCommand", BindingFlags.NonPublic | BindingFlags.Static);
            ((bool)shouldRedactCommand.Invoke(null, new object[] { new BsonDocument("saslStart", 1) })).Should().BeTrue();
            ((bool)shouldRedactCommand.Invoke(null, new object[] { new BsonDocument("find", "c") })).Should().BeFalse();
        }

        [Fact]
        public void HelloHelper_CreateProtocol_passes_null_message_encoder_settings_to_the_connection()
        {
            // the source of the null behind IConnection's MessageEncoderSettings? (Ruling, review finding I1): the hello
            // protocol is built without encoder settings and CommandWireProtocol forwards its field to Send/ReceiveMessage
            var protocol = HelloHelper.CreateProtocol(HelloHelper.CreateCommand(null), null);

            var field = protocol.GetType().GetField("_messageEncoderSettings", BindingFlags.NonPublic | BindingFlags.Instance);
            field.Should().NotBeNull();
            field.GetValue(protocol).Should().BeNull();
        }

        [Fact]
        public void PreferredAddressFamilyComparer_orders_the_preferred_address_family_first()
        {
            var comparerType = Nested(typeof(TcpStreamFactory), "PreferredAddressFamilyComparer");
            var comparer = (IComparer<EndPoint>)Activator.CreateInstance(comparerType, AddressFamily.InterNetworkV6);
            var v4 = new IPEndPoint(IPAddress.Loopback, 27017);
            var v6 = new IPEndPoint(IPAddress.IPv6Loopback, 27017);

            comparer.Compare(v6, v4).Should().Be(-1);
            comparer.Compare(v4, v6).Should().Be(1);
            comparer.Compare(v4, v4).Should().Be(0);
            new EndPoint[] { v4, v6 }.OrderBy(x => x, comparer).Should().Equal(v6, v4);
        }

        // ---- Task 3: server monitoring (server monitor, round-trip-time monitor, heartbeat delay) ----

        private static MethodInfo LocalFunction(Type type, string name) =>
            type.GetMethods(AllDeclared).Single(m => m.Name.Contains("g__" + name + "|"));

        private static ServerMonitorSettings CreateServerMonitorSettings() =>
            new ServerMonitorSettings(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);

        // every type declared in the 7 Task 3 files (RoundTripTimeMonitor.cs also declares IRoundTripTimeMonitor), the
        // private nested ServerMonitor.State included
        private static Type[] Task3Types() => new[]
        {
            typeof(IServerMonitor), typeof(IServerMonitorFactory), typeof(ServerMonitorSettings), typeof(HeartbeatDelay),
            typeof(IRoundTripTimeMonitor), typeof(RoundTripTimeMonitor),
            typeof(ServerMonitor), Nested(typeof(ServerMonitor), "State"),
            typeof(ServerMonitorFactory)
        };

        // the nullable reference positions: C2 (no logger factory or logger when logging is not configured), C9 (no Stable
        // API declared), C5 (the optional environment-variable provider), the state a monitor assigns after construction
        // (the heartbeat connection, the heartbeat delay and the monitor threads), the optional hello result
        // IsUsingStreamingProtocol tests with ?. and the TimerCallback state (the timer is created with a null state)
        private static readonly string[] s_task3Nullable =
        {
            "ServerMonitor._connection", "ServerMonitor._heartbeatDelay", "ServerMonitor._logger", "ServerMonitor._serverApi",
            "ServerMonitor._serverMonitorThread",
            "ServerMonitor..ctor(serverApi)", "ServerMonitor..ctor(loggerFactory)", "ServerMonitor..ctor(environmentVariableProvider)", // both constructors
            "ServerMonitor.IsUsingStreamingProtocol(helloResult)",
            "RoundTripTimeMonitor._roundTripTimeConnection", "RoundTripTimeMonitor._roundTripTimeMonitorThread",
            "RoundTripTimeMonitor._serverApi", "RoundTripTimeMonitor._logger",
            "RoundTripTimeMonitor..ctor(serverApi)", "RoundTripTimeMonitor..ctor(logger)",
            "ServerMonitorFactory._loggerFactory", "ServerMonitorFactory._serverApi",
            "ServerMonitorFactory..ctor(serverApi)", "ServerMonitorFactory..ctor(loggerFactory)",
            "HeartbeatDelay.TimerCallback(state)"
        };

        [Fact]
        public void Task3_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task3Types(), s_task3Nullable, failures);

            failures.Should().BeEmpty();
            s_task3Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task3Nullable.Contains(key)).Should().HaveCount(s_task3Nullable.Length + 3); // three ServerMonitor constructor keys twice
            visited.Should().HaveCount(90); // every reference position of the 9 types (independent of the annotations), counted by hand:
            // IServerMonitor 2 (Description, Lock; the event accessors are compiler-generated), IServerMonitorFactory 3, ServerMonitorSettings 0
            // (value-typed positions; the synthesized record members are compiler-generated), HeartbeatDelay 4, IRoundTripTimeMonitor 0,
            // RoundTripTimeMonitor 16 (10 fields, 6 method positions), ServerMonitor 52 (18 fields, 2 properties, 17 constructor
            // positions, 15 method positions; the field-like event and the local functions are compiler-generated), State 0,
            // ServerMonitorFactory 13
        }

        [Fact]
        public void Task3_pins()
        {
            // C2/C5/C9 on both ServerMonitor constructors, the RoundTripTimeMonitor constructor and the factory
            var serverMonitorConstructors = typeof(ServerMonitor).GetConstructors();
            serverMonitorConstructors.Should().HaveCount(2);
            foreach (var constructor in serverMonitorConstructors)
            {
                AssertParameters(constructor, "serverApi", "loggerFactory", "environmentVariableProvider");
            }

            AssertParameters(typeof(RoundTripTimeMonitor).GetConstructors().Single(), "serverApi", "logger");
            AssertParameters(typeof(ServerMonitorFactory).GetConstructors().Single(), "serverApi", "loggerFactory");
            var create = Methods(typeof(ServerMonitorFactory), "Create").Single();
            AssertParameters(create);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);

            // the state a monitor assigns after construction
            foreach (var name in new[] { "_connection", "_heartbeatDelay", "_serverMonitorThread", "_logger", "_serverApi" })
            {
                Field(typeof(ServerMonitor), name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            foreach (var name in new[] { "_roundTripTimeConnection", "_roundTripTimeMonitorThread", "_logger", "_serverApi" })
            {
                Field(typeof(RoundTripTimeMonitor), name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            // C8: the current description is never null (the volatile-read idiom stores nothing)
            Field(typeof(ServerMonitor), "_currentDescription").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ServerMonitor), "Description").ReadState.Should().Be(NullabilityState.NotNull);

            // C7: the field-like event (and its backing field) is null until someone subscribes; the interface event stays non-null
            s_context.Create(typeof(ServerMonitor).GetEvent("DescriptionChanged")).ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(ServerMonitor), "DescriptionChanged").ReadState.Should().Be(NullabilityState.Nullable);
            s_context.Create(typeof(IServerMonitor).GetEvent("DescriptionChanged")).ReadState.Should().Be(NullabilityState.NotNull);

            // the optional hello result, the heartbeat exception (null after a successful heartbeat) and the callback states
            AssertParameters(Methods(typeof(ServerMonitor), "IsUsingStreamingProtocol").Single(), "helloResult");
            AssertParameters(LocalFunction(typeof(ServerMonitor), "IsNetworkError"), "ex");
            AssertParameters(LocalFunction(typeof(ServerMonitor), "ThreadStart"), "monitorCancellationToken");
            AssertParameters(Methods(typeof(HeartbeatDelay), "TimerCallback").Single(), "state");

            // the description plumbing is non-null in and out
            foreach (var name in new[] { "SetDescription", "OnDescriptionChanged", "TryCancelAndDispose", "InitializeConnection", "InitializeHelloProtocol", "GetHelloResult" })
            {
                foreach (var method in Methods(typeof(ServerMonitor), name))
                {
                    AssertParameters(method);
                    if (method.ReturnType != typeof(void))
                    {
                        Return(method).ReadState.Should().Be(NullabilityState.NotNull, name);
                    }
                }
            }
        }

        [Fact]
        public void Task3_interface_parity()
        {
            AssertInterfaceParity(typeof(ServerMonitor), typeof(IServerMonitor), "add_DescriptionChanged(value)", "remove_DescriptionChanged(value)");
            AssertInterfaceParity(typeof(ServerMonitorFactory), typeof(IServerMonitorFactory));
            AssertInterfaceParity(typeof(RoundTripTimeMonitor), typeof(IRoundTripTimeMonitor));
        }

        [Fact]
        public void ServerMonitorFactory_accepts_null_collaborators_and_creates_a_monitor_with_the_initial_description()
        {
            var factory = new ServerMonitorFactory(CreateServerMonitorSettings(), Mock.Of<IConnectionFactory>(), new EventAggregator(), null, null);
            var serverId = new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017));

            var monitor = factory.Create(serverId, serverId.EndPoint); // never initialized: no thread, no connection
            try
            {
                monitor.Should().BeOfType<ServerMonitor>();
                monitor.Description.Should().NotBeNull();
                monitor.Description.Type.Should().Be(ServerType.Unknown);
                monitor.Description.ReasonChanged.Should().Be("InitialDescription");
                monitor.CancelCurrentCheck(); // no heartbeat connection yet: nothing to dispose
            }
            finally
            {
                monitor.Dispose(); // no connection, no heartbeat delay, no thread
            }

            var exception = Record.Exception(() => monitor.Dispose());
            exception.Should().BeNull();
        }

        [Fact]
        public void RoundTripTimeMonitor_with_a_null_logger_and_server_api_is_not_started_and_disposes()
        {
            var serverId = new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017));
            var monitor = new RoundTripTimeMonitor(Mock.Of<IConnectionFactory>(), serverId, serverId.EndPoint, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), null, null);
            try
            {
                monitor.IsStarted.Should().BeFalse();
                monitor.AddSample(TimeSpan.FromMilliseconds(10));
                monitor.Average.Should().Be(TimeSpan.FromMilliseconds(10));
                monitor.Reset();
            }
            finally
            {
                var exception = Record.Exception(() => monitor.Dispose()); // no connection, no logger
                exception.Should().BeNull();
            }
        }

        [Fact]
        public void HeartbeatDelay_can_request_a_heartbeat_and_dispose()
        {
            var delay = new HeartbeatDelay(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30));
            try
            {
                delay.RequestHeartbeat(); // too early: the timer is moved to the earliest allowed heartbeat
                delay.Task.IsCompleted.Should().BeFalse();
            }
            finally
            {
                delay.Dispose();
            }

            var immediate = new HeartbeatDelay(TimeSpan.FromMinutes(1), TimeSpan.Zero);
            try
            {
                immediate.RequestHeartbeat(); // the minimum interval has passed: the heartbeat is due at once
                immediate.Task.IsCompleted.Should().BeTrue();
            }
            finally
            {
                immediate.Dispose();
            }

            // the timer is created with a null state, which TimerCallback ignores
            var callback = new HeartbeatDelay(TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(500));
            try
            {
                Methods(typeof(HeartbeatDelay), "TimerCallback").Single().Invoke(callback, new object[] { null });
                callback.Task.IsCompleted.Should().BeTrue();
            }
            finally
            {
                callback.Dispose();
            }
        }

        // ---- Task 4: cluster clock, server contracts, servers and channels ----

        // every type declared in the 10 Task 4 files (IServer.cs also declares IClusterableServer and ISelectedServer), the
        // private nested Server.State and ServerChannel.ChannelState included (built in a method, not a static initializer,
        // so that a renamed nested type fails only the facts that use it)
        private static Type[] Task4Types() => new[]
        {
            typeof(IClusterClock), typeof(ClusterClock),
            typeof(IServer), typeof(IClusterableServer), typeof(ISelectedServer), typeof(IClusterableServerFactory),
            typeof(Server), Nested(typeof(Server), "State"), typeof(DefaultServer), typeof(LoadBalancedServer),
            typeof(SelectedServer), typeof(ServerChannel), Nested(typeof(ServerChannel), "ChannelState"),
            typeof(ServerFactory)
        };

        // the nullable reference positions: the cluster time (null until the first AdvanceClusterTime) and the null-tolerant
        // GreaterClusterTime, C9 (no Stable API declared; no response topology version), C2 (no logger factory when logging is
        // not configured), the C7 handler's sender, the optional command response IsStaleStateChangeError reads, and the
        // IChannel.Command inputs that product callers pass as null (the read preference of killCursors, the command payloads
        // and post-write action of every non-batched command, the encoder settings of endSessions)
        private static readonly string[] s_task4Nullable =
        {
            "IClusterClock.ClusterTime", "ClusterClock._clusterTime", "ClusterClock.ClusterTime",
            "ClusterClock.GreaterClusterTime(x)", "ClusterClock.GreaterClusterTime(y)", "ClusterClock.GreaterClusterTime()",
            "IServer.ServerApi", "IClusterableServer.Invalidate(responseTopologyVersion)",
            "Server._serverApi", "Server.ServerApi", "Server..ctor(serverApi)",
            "Server.Invalidate(responseTopologyDescription)", // the public and the protected abstract overload
            "DefaultServer..ctor(serverApi)", "DefaultServer.Invalidate(topologyVersion)", "DefaultServer.OnMonitorDescriptionChanged(sender)",
            "DefaultServer.ShouldInvalidateServer(invalidatingResponseTopologyVersion)",
            "LoadBalancedServer..ctor(serverApi)", "LoadBalancedServer.Invalidate(topologyVersion)",
            "SelectedServer.ServerApi",
            "ServerChannel.Command(readPreference)", "ServerChannel.Command(commandPayloads)", "ServerChannel.Command(postWriteAction)",
            "ServerChannel.Command(messageEncoderSettings)",
            "ServerChannel.CommandAsync(readPreference)", "ServerChannel.CommandAsync(commandPayloads)", "ServerChannel.CommandAsync(postWriteAction)",
            "ServerChannel.CommandAsync(messageEncoderSettings)",
            "ServerFactory._serverApi", "ServerFactory._loggerFactory", "ServerFactory..ctor(serverApi)", "ServerFactory..ctor(loggerFactory)"
        };

        [Fact]
        public void Task4_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task4Types(), s_task4Nullable, failures);

            failures.Should().BeEmpty();
            s_task4Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task4Nullable.Contains(key)).Should().HaveCount(s_task4Nullable.Length + 1); // Server.Invalidate(responseTopologyDescription) twice
            visited.Should().HaveCount(177); // every reference position of the 14 types (independent of the annotations), counted by hand:
            // IClusterClock 2, ClusterClock 6, IServer 11 (5 properties, 6 method positions; the event accessors are compiler-generated),
            // IClusterableServer 3, ISelectedServer 1, IClusterableServerFactory 4, Server 41 (8 fields, 7 properties, 7 constructor
            // positions, 19 method positions; the field-like event and the local functions are compiler-generated), State 0,
            // DefaultServer 25 (4 fields, 1 property, 8 constructor positions, 12 method positions), LoadBalancedServer 16,
            // SelectedServer 18 (the custom event accessors count), ServerChannel 34 (3 fields, 2 properties, 2 constructor
            // positions, 27 method positions), ChannelState 0, ServerFactory 16
        }

        [Fact]
        public void Task4_pins()
        {
            // the cluster time is null until the first AdvanceClusterTime, whose argument is guarded; GreaterClusterTime
            // tolerates either input being null (and returns null only when both are), with no flow attribute (its only
            // caller, the oblivious CommandWireProtocol, tests the result for null)
            Property(typeof(IClusterClock), "ClusterTime").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(ClusterClock), "ClusterTime").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(ClusterClock), "_clusterTime").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(ClusterClock), "AdvanceClusterTime").Single());
            var greaterClusterTime = Methods(typeof(ClusterClock), "GreaterClusterTime").Single();
            AssertParameters(greaterClusterTime, "x", "y");
            Return(greaterClusterTime).ReadState.Should().Be(NullabilityState.Nullable);
            FlowAttributes(greaterClusterTime.ReturnParameter).Should().BeEmpty();

            // C9: no Stable API declared; the response topology version of Invalidate
            Property(typeof(IServer), "ServerApi").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(Server), "ServerApi").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(SelectedServer), "ServerApi").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(Server), "_serverApi").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(typeof(Server).GetConstructors(AllDeclared).Single(), "serverApi");
            AssertParameters(typeof(DefaultServer).GetConstructors().Single(), "serverApi");
            AssertParameters(typeof(LoadBalancedServer).GetConstructors().Single(), "serverApi");
            AssertParameters(Methods(typeof(IClusterableServer), "Invalidate").Single(), "responseTopologyVersion");
            var serverInvalidates = Methods(typeof(Server), "Invalidate");
            serverInvalidates.Should().HaveCount(2);
            foreach (var invalidate in serverInvalidates)
            {
                AssertParameters(invalidate, "responseTopologyDescription");
            }

            AssertParameters(Methods(typeof(DefaultServer), "Invalidate").Single(), "topologyVersion");
            AssertParameters(Methods(typeof(LoadBalancedServer), "Invalidate").Single(), "topologyVersion");

            // C7: the field-like event (and its backing field) is null until someone subscribes; the interface event and
            // SelectedServer's forwarding event stay non-null; the monitor handler's sender is object? (EventHandler<T>)
            s_context.Create(typeof(Server).GetEvent("DescriptionChanged")).ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(Server), "DescriptionChanged").ReadState.Should().Be(NullabilityState.Nullable);
            s_context.Create(typeof(IServer).GetEvent("DescriptionChanged")).ReadState.Should().Be(NullabilityState.NotNull);
            s_context.Create(typeof(SelectedServer).GetEvent("DescriptionChanged")).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(DefaultServer), "OnMonitorDescriptionChanged").Single(), "sender");
            AssertParameters(Methods(typeof(Server), "TriggerServerDescriptionChanged").Single());

            // the staleness check: a command response may be absent, and no topology version invalidates on a stale or
            // network error
            AssertParameters(Methods(typeof(DefaultServer), "ShouldInvalidateServer").Single(), "invalidatingResponseTopologyVersion");
            AssertParameters(LocalFunction(typeof(DefaultServer), "IsStaleStateChangeError"), "response", "nonStaleResponseTopologyVersion");

            // C8: the current descriptions are never null (the load-balanced volatile-read idiom stores nothing)
            Field(typeof(DefaultServer), "_currentDescription").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(LoadBalancedServer), "_currentDescription").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(LoadBalancedServer), "Description").ReadState.Should().Be(NullabilityState.NotNull);

            // the exception handlers (2b row 306) and the effective exception are non-null in and out
            foreach (var name in new[] { "HandleChannelException", "HandleExceptionOnOpen", "HandleBeforeHandshakeCompletesException", "HandleAfterHandshakeCompletesException", "ShouldClearConnectionPoolForChannelException" })
            {
                AssertParameters(Methods(typeof(Server), name).Single());
            }

            Return(LocalFunction(typeof(Server), "GetEffectiveException")).ReadState.Should().Be(NullabilityState.NotNull);

            // channels: C6 keeps the connection description non-null; GetChannel(Async) and Fork return non-null channels
            Property(typeof(ServerChannel), "ConnectionDescription").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ServerChannel), "Connection").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(ServerChannel), "Fork").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "Command", "CommandAsync" })
            {
                AssertParameters(Methods(typeof(ServerChannel), name).Single(), "readPreference", "commandPayloads", "postWriteAction", "messageEncoderSettings");
            }

            foreach (var type in new[] { typeof(IServer), typeof(Server), typeof(SelectedServer) })
            {
                Return(Methods(type, "GetChannel").Single()).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                GenericArgumentStates(Return(Methods(type, "GetChannelAsync").Single())).Should().Equal(new[] { NullabilityState.NotNull }, type.Name);
            }

            // C2/C9 on the factory; CreateServer is non-null in and out
            AssertParameters(typeof(ServerFactory).GetConstructors().Single(), "serverApi", "loggerFactory");
            Field(typeof(ServerFactory), "_serverApi").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(ServerFactory), "_loggerFactory").ReadState.Should().Be(NullabilityState.Nullable);
            var createServer = Methods(typeof(ServerFactory), "CreateServer").Single();
            AssertParameters(createServer);
            Return(createServer).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task4_interface_parity()
        {
            AssertInterfaceParity(typeof(Server), typeof(IServer), "add_DescriptionChanged(value)", "remove_DescriptionChanged(value)");
            AssertInterfaceParity(typeof(Server), typeof(IClusterableServer));
            AssertInterfaceParity(typeof(Server), typeof(IConnectionExceptionHandler));
            AssertInterfaceParity(typeof(SelectedServer), typeof(IServer));
            AssertInterfaceParity(typeof(SelectedServer), typeof(ISelectedServer));
            AssertInterfaceParity(typeof(ServerFactory), typeof(IClusterableServerFactory));
            AssertInterfaceParity(typeof(ClusterClock), typeof(IClusterClock));
        }

        [Fact]
        public void ClusterClock_starts_without_a_cluster_time_and_keeps_the_greater_one()
        {
            var earlier = new BsonDocument("clusterTime", new BsonTimestamp(1, 1));
            var later = new BsonDocument("clusterTime", new BsonTimestamp(2, 1));
            var clock = new ClusterClock();

            clock.ClusterTime.Should().BeNull();
            clock.AdvanceClusterTime(later);
            clock.ClusterTime.Should().BeSameAs(later);
            clock.AdvanceClusterTime(earlier);
            clock.ClusterTime.Should().BeSameAs(later);
            Record.Exception(() => clock.AdvanceClusterTime(null)).Should().BeOfType<ArgumentNullException>();

            ClusterClock.GreaterClusterTime(null, later).Should().BeSameAs(later);
            ClusterClock.GreaterClusterTime(earlier, null).Should().BeSameAs(earlier);
            ClusterClock.GreaterClusterTime(null, null).Should().BeNull();
            ClusterClock.GreaterClusterTime(earlier, later).Should().BeSameAs(later);
        }

        [Fact]
        public void ServerFactory_accepts_null_collaborators_and_creates_servers_without_a_server_api()
        {
            var poolFactory = new Mock<IConnectionPoolFactory>();
            poolFactory.Setup(f => f.CreateConnectionPool(It.IsAny<ServerId>(), It.IsAny<EndPoint>(), It.IsAny<IConnectionExceptionHandler>())).Returns(() => Mock.Of<IConnectionPool>());
            var monitorFactory = new Mock<IServerMonitorFactory>();
            monitorFactory.Setup(f => f.Create(It.IsAny<ServerId>(), It.IsAny<EndPoint>())).Returns(() => Mock.Of<IServerMonitor>());
            var factory = new ServerFactory(false, new ServerSettings(), poolFactory.Object, monitorFactory.Object, new EventAggregator(), null, null);
            var clusterId = new ClusterId();
            var endPoint = new DnsEndPoint("localhost", 27017);

            var server = factory.CreateServer(ClusterType.Unknown, clusterId, new ClusterClock(), endPoint); // never initialized: no monitor thread
            try
            {
                server.Should().BeOfType<DefaultServer>();
                server.ServerApi.Should().BeNull();
                server.IsInitialized.Should().BeFalse();

                server.Invalidate("test", null); // no response topology version (C9)
                server.Description.TopologyVersion.Should().BeNull();
                server.Description.ReasonChanged.Should().Be("InvalidatedBecause:test");
            }
            finally
            {
                server.Dispose();
            }

            var loadBalancedServer = factory.CreateServer(ClusterType.LoadBalanced, clusterId, new ClusterClock(), endPoint);
            try
            {
                loadBalancedServer.Should().BeOfType<LoadBalancedServer>();
                loadBalancedServer.ServerApi.Should().BeNull();
                loadBalancedServer.Description.Should().NotBeNull(); // C8: the volatile read returns the initial description
                loadBalancedServer.Invalidate("test", null); // a no-op in load-balanced mode
            }
            finally
            {
                loadBalancedServer.Dispose();
            }
        }

        [Fact]
        public void ServerChannel_returns_the_description_of_its_connection()
        {
            var serverId = new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017));
            var description = new ConnectionDescription(new ConnectionId(serverId), new HelloResult(new BsonDocument { { "ok", 1 }, { "maxWireVersion", WireVersion.Server44 } }));
            var connection = Mock.Of<IConnectionHandle>(c => c.Description == description);
            var server = Mock.Of<IServer>();

            var channel = new ServerChannel(server, connection);
            try
            {
                channel.Connection.Should().BeSameAs(connection);
                channel.ConnectionDescription.Should().BeSameAs(description);
            }
            finally
            {
                channel.Dispose();
            }

            Mock.Get(server).Verify(s => s.DecrementOutstandingOperationsCount(), Times.Once);
            Mock.Get(connection).Verify(c => c.Dispose(), Times.Once);
        }

        // ---- Task 5: DNS monitoring, internal server selectors and cluster extensions ----

        // every type declared in the 10 Task 5 files (IDnsMonitor.cs also declares the DnsMonitorState enum)
        private static Type[] Task5Types() => new[]
        {
            typeof(IClusterFactory), typeof(DnsMonitorState), typeof(IDnsMonitor), typeof(IDnsMonitorFactory), typeof(IDnsMonitoringCluster),
            typeof(DnsMonitor), typeof(DnsMonitorFactory), typeof(IClusterExtensions),
            typeof(DeprioritizedServersServerSelector), typeof(OperationsCountServerSelector), typeof(WritableServerSelector)
        };

        // the nullable reference positions: the unhandled exception (null until the monitor thread fails), C9 (no
        // srvAllowedHostsSuffix configured, so no SRV parent domain), C2 (no logger factory or logger when logging is not
        // configured), the SRV records of a failed lookup (ComputeRescanDelay tests them with ?.), the optional deprioritized
        // servers and the pinned server (none outside a sharded transaction), and the optional may-use-secondary criteria
        // (the parameterless constructor and WritableServerSelector.Instance leave it null)
        private static readonly string[] s_task5Nullable =
        {
            "IDnsMonitor.UnhandledException", "IDnsMonitorFactory.CreateDnsMonitor(srvAllowedHostsSuffix)",
            "DnsMonitor._srvParentDomain", "DnsMonitor._unhandledException", "DnsMonitor.UnhandledException",
            "DnsMonitor..ctor(srvAllowedHostsSuffix)", "DnsMonitor..ctor(logger)", "DnsMonitor.ComputeRescanDelay(srvRecords)",
            "DnsMonitorFactory._loggerFactory", "DnsMonitorFactory..ctor(loggerFactory)", "DnsMonitorFactory.CreateDnsMonitor(srvAllowedHostsSuffix)",
            "IClusterExtensions.SelectServerAndPinIfNeeded(deprioritizedServers)", "IClusterExtensions.SelectServerAndPinIfNeededAsync(deprioritizedServers)",
            "IClusterExtensions.GetPinnedServerIfValid()",
            "WritableServerSelector._mayUseSecondary", "WritableServerSelector.MayUseSecondary", "WritableServerSelector..ctor(mayUseSecondary)"
        };

        [Fact]
        public void Task5_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task5Types(), s_task5Nullable, failures);

            failures.Should().BeEmpty();
            s_task5Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task5Nullable.Contains(key)).Should().HaveCount(s_task5Nullable.Length);
            visited.Should().HaveCount(81); // every reference position of the 11 types (independent of the annotations), counted by hand:
            // IClusterFactory 1, DnsMonitorState 0, IDnsMonitor 2, IDnsMonitorFactory 5, IDnsMonitoringCluster 2, DnsMonitor 20 (7 fields,
            // 1 property, 7 constructor positions, 5 method positions; the lambda is compiler-generated), DnsMonitorFactory 9,
            // IClusterExtensions 16, DeprioritizedServersServerSelector 8, OperationsCountServerSelector 7, WritableServerSelector 11
        }

        [Fact]
        public void Task5_pins()
        {
            // the unhandled exception is null until the monitor thread fails; Start returns the started thread
            Property(typeof(IDnsMonitor), "UnhandledException").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(DnsMonitor), "UnhandledException").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(DnsMonitor), "_unhandledException").ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(IDnsMonitor), "Start").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(DnsMonitor), "Start").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // C9 (srvAllowedHostsSuffix) and C2 (logger factory, logger); the lookup domain and the service are never null
            foreach (var type in new[] { typeof(IDnsMonitorFactory), typeof(DnsMonitorFactory) })
            {
                var createDnsMonitor = Methods(type, "CreateDnsMonitor").Single();
                AssertParameters(createDnsMonitor, "srvAllowedHostsSuffix");
                Return(createDnsMonitor).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            AssertParameters(typeof(DnsMonitorFactory).GetConstructors().Single(), "loggerFactory");
            Field(typeof(DnsMonitorFactory), "_loggerFactory").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(typeof(DnsMonitor).GetConstructors().Single(), "srvAllowedHostsSuffix", "logger");
            Field(typeof(DnsMonitor), "_srvParentDomain").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(DnsMonitor), "_lookupDomainName").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(DnsMonitor), "_service").ReadState.Should().Be(NullabilityState.NotNull);

            // a failed SRV lookup leaves the records null, and ComputeRescanDelay tolerates that; only resolved records are validated
            AssertParameters(Methods(typeof(DnsMonitor), "ComputeRescanDelay").Single(), "srvRecords");
            AssertParameters(Methods(typeof(DnsMonitor), "GetValidEndPoints").Single());
            AssertParameters(Methods(typeof(IDnsMonitoringCluster), "ProcessDnsException").Single());
            AssertParameters(Methods(typeof(IDnsMonitoringCluster), "ProcessDnsResults").Single());
            Return(Methods(typeof(IClusterFactory), "CreateCluster").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // cluster extensions: optional deprioritized servers, a selected server always returned, a pinned server only
            // inside a sharded transaction
            AssertParameters(Methods(typeof(IClusterExtensions), "SelectServerAndPinIfNeeded").Single(), "deprioritizedServers");
            AssertParameters(Methods(typeof(IClusterExtensions), "SelectServerAndPinIfNeededAsync").Single(), "deprioritizedServers");
            Return(Methods(typeof(IClusterExtensions), "SelectServerAndPinIfNeeded").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(Methods(typeof(IClusterExtensions), "SelectServerAndPinIfNeededAsync").Single())).Should().Equal(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(IClusterExtensions), "PinServerIfNeeded").Single());
            var getPinnedServerIfValid = Methods(typeof(IClusterExtensions), "GetPinnedServerIfValid").Single();
            AssertParameters(getPinnedServerIfValid);
            Return(getPinnedServerIfValid).ReadState.Should().Be(NullabilityState.Nullable);

            // selectors: the may-use-secondary criteria are optional, and CanUseSecondaries returns true only when they are set
            // (a compiler-verified flow attribute on the private method)
            AssertParameters(typeof(WritableServerSelector).GetConstructors().Single(c => c.GetParameters().Length == 1), "mayUseSecondary");
            Field(typeof(WritableServerSelector), "_mayUseSecondary").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(WritableServerSelector), "MayUseSecondary").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(WritableServerSelector), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            var canUseSecondaries = Methods(typeof(WritableServerSelector), "CanUseSecondaries").Single();
            canUseSecondaries.CustomAttributes
                .Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis")
                .Select(a => a.AttributeType.Name + "(" + string.Join(",", a.ConstructorArguments.Select(c => c.Value)) + ")")
                .Should().Equal("MemberNotNullWhenAttribute(True,_mayUseSecondary)");
            AssertParameters(typeof(DeprioritizedServersServerSelector).GetConstructors().Single());
            AssertParameters(typeof(OperationsCountServerSelector).GetConstructors().Single());
            AssertParameters(Methods(typeof(OperationsCountServerSelector), "PopulateServers").Single());
        }

        [Fact]
        public void Task5_interface_parity()
        {
            AssertInterfaceParity(typeof(WritableServerSelector), typeof(IServerSelector));
            AssertInterfaceParity(typeof(OperationsCountServerSelector), typeof(IServerSelector));
            AssertInterfaceParity(typeof(DeprioritizedServersServerSelector), typeof(IServerSelector));
            AssertInterfaceParity(typeof(DnsMonitor), typeof(IDnsMonitor));
            AssertInterfaceParity(typeof(DnsMonitorFactory), typeof(IDnsMonitorFactory));
        }

        [Fact]
        public void WritableServerSelector_without_criteria_selects_only_writable_servers()
        {
            new WritableServerSelector().MayUseSecondary.Should().BeNull();
            new WritableServerSelector(null).MayUseSecondary.Should().BeNull();
            WritableServerSelector.Instance.Should().NotBeNull();
            WritableServerSelector.Instance.MayUseSecondary.Should().BeNull();

            var clusterId = new ClusterId();
            var primary = ServerDescriptionHelper.Connected(clusterId, new DnsEndPoint("localhost", 27017), ServerType.ReplicaSetPrimary);
            var secondary = ServerDescriptionHelper.Connected(clusterId, new DnsEndPoint("localhost", 27018), ServerType.ReplicaSetSecondary);
            var cluster = new ClusterDescription(clusterId, false, null, ClusterType.ReplicaSet, new[] { primary, secondary });

            WritableServerSelector.Instance.SelectServers(cluster, cluster.Servers).Should().Equal(primary);
        }

        [Fact]
        public void DnsMonitorFactory_accepts_a_null_logger_factory_and_creates_a_monitor_that_is_not_started()
        {
            var factory = new DnsMonitorFactory(new EventAggregator(), null);

            var monitor = factory.CreateDnsMonitor(Mock.Of<IDnsMonitoringCluster>(), "mongodb", "a.b.c", null, CancellationToken.None); // never started: no thread, no DNS

            monitor.Should().BeOfType<DnsMonitor>();
            monitor.State.Should().Be(DnsMonitorState.Created);
            monitor.UnhandledException.Should().BeNull();
        }

        [Fact]
        public void DnsMonitor_without_an_allowed_hosts_suffix_has_no_parent_domain_and_rescans_after_60_seconds_without_records()
        {
            var monitor = new DnsMonitor(Mock.Of<IDnsMonitoringCluster>(), Mock.Of<IDnsResolver>(), "mongodb", "a.b.c", null, new EventAggregator(), null, CancellationToken.None); // never started

            typeof(DnsMonitor).GetField("_srvParentDomain", AllDeclared).GetValue(monitor).Should().BeNull();
            typeof(DnsMonitor).GetField("_service", AllDeclared).GetValue(monitor).Should().Be("_mongodb._tcp.a.b.c");
            monitor.UnhandledException.Should().BeNull();
            Methods(typeof(DnsMonitor), "ComputeRescanDelay").Single().Invoke(monitor, new object[] { null }).Should().Be(TimeSpan.FromSeconds(60)); // a failed lookup
        }

        [Fact]
        public async Task IClusterExtensions_select_without_pinning_outside_a_transaction_and_pin_in_a_sharded_transaction()
        {
            var selected = Mock.Of<IServer>();
            var cluster = new Mock<IClusterInternal>();
            cluster.Setup(c => c.Description).Returns(new ClusterDescription(new ClusterId(), false, null, ClusterType.Sharded, Array.Empty<ServerDescription>()));
            var selectors = new List<IServerSelector>();
            cluster.Setup(c => c.SelectServer(It.IsAny<OperationContext>(), It.IsAny<IServerSelector>())).Callback<OperationContext, IServerSelector>((_, s) => selectors.Add(s)).Returns(selected);
            cluster.Setup(c => c.SelectServerAsync(It.IsAny<OperationContext>(), It.IsAny<IServerSelector>())).Callback<OperationContext, IServerSelector>((_, s) => selectors.Add(s)).ReturnsAsync(selected);

            // not in a transaction: the selected server, no pinning; the selector is wrapped only when servers are deprioritized
            var session = new Mock<ICoreSessionHandle>();
            using (var operationContext = new OperationContext(session.Object))
            {
                cluster.Object.SelectServerAndPinIfNeeded(operationContext, WritableServerSelector.Instance, null).Should().BeSameAs(selected);
                (await cluster.Object.SelectServerAndPinIfNeededAsync(operationContext, WritableServerSelector.Instance, null)).Should().BeSameAs(selected);
                cluster.Object.SelectServerAndPinIfNeeded(operationContext, WritableServerSelector.Instance, Array.Empty<ServerDescription>()).Should().BeSameAs(selected);
            }

            selectors.Should().HaveCount(3);
            selectors[0].Should().BeSameAs(WritableServerSelector.Instance);
            selectors[1].Should().BeSameAs(WritableServerSelector.Instance);
            selectors[2].Should().BeOfType<DeprioritizedServersServerSelector>();

            // a starting sharded transaction: the selected server is pinned; once in progress, the pinned server is returned
            var transaction = new CoreTransaction(1, new TransactionOptions());
            var transactionSession = new Mock<ICoreSessionHandle>();
            transactionSession.Setup(s => s.IsInTransaction).Returns(true);
            transactionSession.Setup(s => s.CurrentTransaction).Returns(transaction);
            using (var operationContext = new OperationContext(transactionSession.Object))
            {
                cluster.Object.SelectServerAndPinIfNeeded(operationContext, WritableServerSelector.Instance, null).Should().BeSameAs(selected);
                transaction.PinnedServer.Should().BeSameAs(selected);

                var pinned = Mock.Of<IServer>();
                transaction.PinnedServer = pinned;
                transaction.SetState(CoreTransactionState.InProgress);
                cluster.Object.SelectServerAndPinIfNeeded(operationContext, WritableServerSelector.Instance, null).Should().BeSameAs(pinned);
                (await cluster.Object.SelectServerAndPinIfNeededAsync(operationContext, WritableServerSelector.Instance, null)).Should().BeSameAs(pinned);
            }

            selectors.Should().HaveCount(4); // the pinned server was returned without selecting
        }

        // ---- Task 6: cluster implementations and the cluster factory ----

        // every type declared in the 5 Task 6 files, the nested types included (Cluster.ExpirableClusterDescription is
        // internal; the State classes, Cluster.ServerSelectionWaitQueue with its disposer and MultiServerCluster.ElectionInfo
        // are private)
        private static Type[] Task6Types()
        {
            var waitQueue = Nested(typeof(Cluster), "ServerSelectionWaitQueue");
            return new[]
            {
                typeof(Cluster), typeof(Cluster.ExpirableClusterDescription), Nested(typeof(Cluster), "State"),
                Nested(typeof(Cluster), "RapidHeartbeatTimerCallbackState"), waitQueue, Nested(waitQueue, "ServerSelectionQueueDisposer"),
                typeof(SingleServerCluster), Nested(typeof(SingleServerCluster), "State"),
                typeof(MultiServerCluster), Nested(typeof(MultiServerCluster), "State"), Nested(typeof(MultiServerCluster), "ElectionInfo"),
                typeof(LoadBalancedCluster), Nested(typeof(LoadBalancedCluster), "State"),
                typeof(ClusterFactory)
            };
        }

        // the two Cluster.SelectServer overloads differ only in their result (the private helper returns null when no
        // connected server matches the selection)
        private static readonly string[] s_task6ArityKeyed = { "Cluster.SelectServer" };

        // the nullable reference positions: C2 (no logger factory when logging is not configured), C9 (optional session
        // options; no replica set name configured; no DNS monitor factory supplied), the Try* out servers, the private
        // selection helper's no-match result, the connected-server lists computed on first use, the TimerCallback state (the
        // timer is created with a null state), the C7 handlers' senders, the state a cluster assigns after construction (the
        // single or load-balanced server, the DNS monitor thread) and the election id, which a primary may omit (C11)
        private static readonly string[] s_task6Nullable =
        {
            "Cluster..ctor(loggerFactory)", "Cluster.StartSession(options)", "Cluster.TryGetServer(server)", "Cluster.SelectServer/3()",
            "ExpirableClusterDescription._connectedServers", "ExpirableClusterDescription._connectedServerDescriptions",
            "ServerSelectionWaitQueue.RapidHeartbeatTimerCallback(args)",
            "SingleServerCluster._server", "SingleServerCluster._replicaSetName", "SingleServerCluster..ctor(loggerFactory)",
            "SingleServerCluster.ServerDescriptionChanged(sender)", "SingleServerCluster.TryGetServer(server)",
            "MultiServerCluster._dnsMonitorThread", "MultiServerCluster._replicaSetName", "MultiServerCluster..ctor(loggerFactory)",
            "MultiServerCluster..ctor(dnsMonitorFactory)", "MultiServerCluster.ServerDescriptionChangedHandler(sender)",
            "MultiServerCluster.TryGetServer(server)",
            "ElectionInfo._electionId", "ElectionInfo.ElectionId", "ElectionInfo..ctor(electionId)",
            "ElectionInfo.Compare(electionId)", // both overloads
            "ElectionInfo.Compare()", "ElectionInfo.Equals(obj)",
            "LoadBalancedCluster._dnsMonitorThread", "LoadBalancedCluster._server",
            "LoadBalancedCluster..ctor(loggerFactory)", // both constructors
            "LoadBalancedCluster.StartSession(options)", "LoadBalancedCluster.ServerDescriptionChangedHandler(sender)",
            "ClusterFactory._loggerFactory", "ClusterFactory..ctor(loggerFactory)"
        };

        [Fact]
        public void Task6_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task6Types(), s_task6Nullable, failures, s_task6ArityKeyed);

            failures.Should().BeEmpty();
            s_task6Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task6Nullable.Contains(key)).Should().HaveCount(s_task6Nullable.Length + 2); // ElectionInfo.Compare(electionId) and LoadBalancedCluster..ctor(loggerFactory) twice
            visited.Should().HaveCount(210); // every reference position of the 14 types (independent of the annotations), counted by hand:
            // Cluster 55 (6 properties, 12 fields, 32 method positions, 5 constructor positions; the field-like event, the
            // property backing fields and the lambdas are compiler-generated, BeginServerSelection returns a value tuple),
            // ExpirableClusterDescription 12, the 3 State classes 0, RapidHeartbeatTimerCallbackState 0, ServerSelectionWaitQueue
            // 10, ServerSelectionQueueDisposer 2, SingleServerCluster 13, MultiServerCluster 45 (1 property, 9 fields, 29 method
            // positions, 6 constructor positions), ElectionInfo 7, LoadBalancedCluster 48 (4 properties, 15 fields, 18 method
            // positions, 5 + 6 constructor positions), ClusterFactory 18 (the local functions are compiler-generated)
        }

        [Fact]
        public void Task6_pins()
        {
            // C4: the supported minimum is a known wire version, so its server version is never null
            Property(typeof(Cluster), "MinSupportedServerVersion").ReadState.Should().Be(NullabilityState.NotNull);

            // C2: no logger factory when logging is not configured (every cluster constructor and the factory)
            AssertParameters(typeof(Cluster).GetConstructors(AllDeclared).Single(c => !c.IsStatic), "loggerFactory"); // the protected one
            AssertParameters(typeof(SingleServerCluster).GetConstructors().Single(), "loggerFactory");
            AssertParameters(typeof(MultiServerCluster).GetConstructors().Single(), "loggerFactory", "dnsMonitorFactory");
            var loadBalancedConstructors = typeof(LoadBalancedCluster).GetConstructors();
            loadBalancedConstructors.Should().HaveCount(2);
            foreach (var constructor in loadBalancedConstructors)
            {
                AssertParameters(constructor, "loggerFactory");
            }

            AssertParameters(typeof(ClusterFactory).GetConstructors().Single(), "loggerFactory");
            Field(typeof(ClusterFactory), "_loggerFactory").ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(ClusterFactory), "CreateCluster").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // C9: optional session options (the IClusterInternal shape), no replica set name configured
            AssertParameters(Methods(typeof(Cluster), "StartSession").Single(), "options");
            AssertParameters(Methods(typeof(LoadBalancedCluster), "StartSession").Single(), "options");
            Field(typeof(SingleServerCluster), "_replicaSetName").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(MultiServerCluster), "_replicaSetName").ReadState.Should().Be(NullabilityState.Nullable);

            // C7: the field-like events (and their backing fields) are null until someone subscribes; the interface event
            // stays non-null; the server handlers' sender is object? (EventHandler<T>)
            foreach (var type in new[] { typeof(Cluster), typeof(LoadBalancedCluster) })
            {
                s_context.Create(type.GetEvent("DescriptionChanged")).ReadState.Should().Be(NullabilityState.Nullable, type.Name);
                Field(type, "DescriptionChanged").ReadState.Should().Be(NullabilityState.Nullable, type.Name);
            }

            s_context.Create(typeof(IClusterInternal).GetEvent("DescriptionChanged")).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(SingleServerCluster), "ServerDescriptionChanged").Single(), "sender");
            AssertParameters(Methods(typeof(MultiServerCluster), "ServerDescriptionChangedHandler").Single(), "sender");
            AssertParameters(Methods(typeof(LoadBalancedCluster), "ServerDescriptionChangedHandler").Single(), "sender");

            // the Try* rule on the abstract TryGetServer and both overrides
            foreach (var type in new[] { typeof(Cluster), typeof(SingleServerCluster), typeof(MultiServerCluster) })
            {
                var tryGetServer = Methods(type, "TryGetServer").Single();
                AssertParameters(tryGetServer, "server");
                FlowAttributes(tryGetServer.GetParameters().Single(p => p.Name == "server")).Should().Equal(new[] { "NotNullWhenAttribute(True)" }, type.Name);
            }

            // selection: the public SelectServer(Async) return a server; the private helper returns null when nothing matches
            var selectServers = Methods(typeof(Cluster), "SelectServer");
            selectServers.Should().HaveCount(2);
            Return(selectServers.Single(m => m.IsPublic)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(selectServers.Single(m => m.IsPrivate)).ReadState.Should().Be(NullabilityState.Nullable);
            GenericArgumentStates(Return(Methods(typeof(Cluster), "SelectServerAsync").Single())).Should().Equal(NullabilityState.NotNull);
            Return(Methods(typeof(LoadBalancedCluster), "SelectServer").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // the connected-server lists are computed on first use: nullable fields, non-null properties, and a
            // compiler-verified flow attribute for the list the early return tests
            var expirable = typeof(Cluster.ExpirableClusterDescription);
            Field(expirable, "_connectedServers").ReadState.Should().Be(NullabilityState.Nullable);
            Field(expirable, "_connectedServerDescriptions").ReadState.Should().Be(NullabilityState.Nullable);
            Property(expirable, "ConnectedServers").ReadState.Should().Be(NullabilityState.NotNull);
            Property(expirable, "ConnectedServerDescriptions").ReadState.Should().Be(NullabilityState.NotNull);
            Methods(expirable, "EnsureConnectedServersInitialized").Single().CustomAttributes
                .Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis")
                .Select(a => a.AttributeType.Name + "(" + string.Join(",", a.ConstructorArguments.Select(c => c.Value)) + ")")
                .Should().Equal("MemberNotNullAttribute(_connectedServers)");

            // the timer is created with a null state; the server and DNS monitor thread exist only after Initialize
            AssertParameters(Methods(Nested(typeof(Cluster), "ServerSelectionWaitQueue"), "RapidHeartbeatTimerCallback").Single(), "args");
            Field(typeof(SingleServerCluster), "_server").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(LoadBalancedCluster), "_server").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(MultiServerCluster), "_dnsMonitorThread").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(LoadBalancedCluster), "_dnsMonitorThread").ReadState.Should().Be(NullabilityState.Nullable);

            // C11: a primary may omit the election id; Compare returns null for a stale primary
            var electionInfo = Nested(typeof(MultiServerCluster), "ElectionInfo");
            AssertParameters(electionInfo.GetConstructors().Single(), "electionId");
            Field(electionInfo, "_electionId").ReadState.Should().Be(NullabilityState.Nullable);
            Property(electionInfo, "ElectionId").ReadState.Should().Be(NullabilityState.Nullable);
            var compare = Methods(electionInfo, "Compare").Single(m => m.GetParameters().Length == 3);
            AssertParameters(compare, "electionId");
            Return(compare).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(electionInfo, "Compare").Single(m => m.GetParameters().Length == 1), "electionId");
            AssertParameters(Methods(electionInfo, "Equals").Single(), "obj");
            Field(typeof(MultiServerCluster), "_maxElectionInfo").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task6_interface_parity()
        {
            AssertInterfaceParity(typeof(Cluster), typeof(IClusterInternal), "add_DescriptionChanged(value)", "remove_DescriptionChanged(value)");
            AssertInterfaceParity(typeof(Cluster), typeof(ICluster));
            AssertInterfaceParity(typeof(LoadBalancedCluster), typeof(IClusterInternal), "add_DescriptionChanged(value)", "remove_DescriptionChanged(value)");
            AssertInterfaceParity(typeof(LoadBalancedCluster), typeof(ICluster));
            AssertInterfaceParity(typeof(ClusterFactory), typeof(IClusterFactory));
            AssertInterfaceParity(typeof(MultiServerCluster), typeof(IDnsMonitoringCluster));
            AssertInterfaceParity(typeof(LoadBalancedCluster), typeof(IDnsMonitoringCluster));
        }

        [Fact]
        public void Cluster_MinSupportedServerVersion_is_the_server_version_of_the_minimum_supported_wire_version()
        {
            Cluster.MinSupportedServerVersion.Should().NotBeNull();
            Cluster.MinSupportedServerVersion.Should().Be(WireVersion.ToServerVersion(Cluster.SupportedWireVersionRange.Min));
        }

        [Fact]
        public void ClusterFactory_with_a_null_logger_factory_creates_uninitialized_clusters_that_dispose_cleanly()
        {
            var clientMetadata = new ClientMetadata(null, null);
            var cases = new (ClusterSettings Settings, Type ClusterType)[]
            {
                (new ClusterSettings(), typeof(MultiServerCluster)),
                (new ClusterSettings(directConnection: true), typeof(SingleServerCluster)),
                (new ClusterSettings(loadBalanced: true), typeof(LoadBalancedCluster))
            };

            foreach (var (settings, clusterType) in cases)
            {
                var factory = new ClusterFactory(settings, Mock.Of<IClusterableServerFactory>(), new EventAggregator(), null, clientMetadata);

                var cluster = factory.CreateCluster(); // never initialized: no server, no monitor or DNS thread
                try
                {
                    cluster.Should().BeOfType(clusterType);
                    cluster.Description.Type.Should().Be(ClusterType.Unknown);
                    cluster.Servers.Should().BeEmpty();
                }
                finally
                {
                    var exception = Record.Exception(() => cluster.Dispose());
                    exception.Should().BeNull(clusterType.Name);
                }
            }
        }

        [Fact]
        public void StartSession_with_null_options_on_an_uninitialized_cluster_returns_a_session_with_default_options()
        {
            var clientMetadata = new ClientMetadata(null, null);
            foreach (var settings in new[] { new ClusterSettings(), new ClusterSettings(loadBalanced: true) })
            {
                var cluster = new ClusterFactory(settings, Mock.Of<IClusterableServerFactory>(), new EventAggregator(), null, clientMetadata).CreateCluster(); // never initialized
                try
                {
                    var session = cluster.StartSession(null);
                    try
                    {
                        session.Should().BeOfType<CoreSessionHandle>();
                        session.Options.Should().NotBeNull();
                        session.Options.IsImplicit.Should().BeFalse();
                        session.Options.IsCausallyConsistent.Should().BeFalse();
                        session.IsInTransaction.Should().BeFalse();
                    }
                    finally
                    {
                        session.Dispose(); // returns a server session to the pool: no server involved
                    }
                }
                finally
                {
                    cluster.Dispose();
                }
            }
        }

        [Fact]
        public void ElectionInfo_Equals_null_is_false_and_Compare_returns_null_for_a_stale_primary()
        {
            var electionInfoType = Nested(typeof(MultiServerCluster), "ElectionInfo");
            var compare = Methods(electionInfoType, "Compare").Single(m => m.GetParameters().Length == 3);
            var older = new ElectionId(ObjectId.Parse("000000000000000000000001"));
            var newer = new ElectionId(ObjectId.Parse("000000000000000000000002"));

            var initial = Activator.CreateInstance(electionInfoType, AllDeclared, null, new object[] { null, null }, null); // the cluster's initial (null, null)
            initial.Equals(null).Should().BeFalse();
            initial.Equals(Activator.CreateInstance(electionInfoType, AllDeclared, null, new object[] { null, null }, null)).Should().BeTrue();

            var current = Activator.CreateInstance(electionInfoType, AllDeclared, null, new object[] { 1, newer }, null);
            compare.Invoke(current, new object[] { 1, older, WireVersion.Server60 }).Should().BeNull(); // a stale primary
            compare.Invoke(current, new object[] { null, null, WireVersion.Server60 }).Should().BeNull(); // a missing election id orders lowest: stale
            var accepted = compare.Invoke(initial, new object[] { 1, null, WireVersion.Server60 }); // the initial tuple accepts a primary without an election id
            accepted.Should().NotBeNull();
            electionInfoType.GetProperty("ElectionId").GetValue(accepted).Should().BeNull();
        }
    }
}
#endif
