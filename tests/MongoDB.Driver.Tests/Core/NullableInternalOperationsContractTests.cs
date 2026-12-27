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
using System.Reflection;
using System.Threading;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Operations;
using MongoDB.Driver.Core.Operations.ElementNameValidators;
using MongoDB.Driver.Core.Servers;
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
                        __context.Create(targetParameters[j]).ReadState.Should().Be(NullabilityState.Nullable, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} (widened)");
                        __context.Create(interfaceParameters[j]).ReadState.Should().Be(NullabilityState.NotNull, $"{@interface.Name}.{interfaceMethod.Name} parameter {interfaceParameters[j].Name} (widened)");
                        continue;
                    }

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                }
            }

            widenedSeen.Should().BeEquivalentTo(widenedParameters, $"every widened parameter of {implementer.Name} vs {@interface.Name} should exist");
        }

        // E18: every method Foo declared by the type that has a FooAsync twin (the same parameter types, apart from a trailing
        // CancellationToken of the twin) is annotated identically: the parameters carry the same nullability, and the
        // Task<T> element of FooAsync carries Foo's return nullability (the raw flag for a bare type parameter, whose
        // NullabilityInfo state is TFM-variable). Returns the number of twin pairs compared.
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
                var syncMethod = methods.SingleOrDefault(m => m.Name == syncName && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(asyncParameters.Select(p => p.ParameterType)));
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
    }
}
#endif
