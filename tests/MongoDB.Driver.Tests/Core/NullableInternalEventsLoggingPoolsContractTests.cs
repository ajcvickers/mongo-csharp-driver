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
// net472 relies on the four-TFM library build (zero warnings) for annotation coverage. The four
// Core/Events/Diagnostics/PerformanceCounters types compile only on net472, so they are covered by that build and the
// net472 IL comparison alone.
#if NET6_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using FluentAssertions;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Clusters.ServerSelectors;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Events.Diagnostics;
using Xunit;

namespace MongoDB.Driver.Tests.Core
{
    // Contract tests for the nullable rollout of the Driver's internal Core/Events, Core/Logging and Core/ConnectionPools
    // types (Pass 2b): annotations that encode a deliberate decision must be visible through reflection. Every type here
    // is internal (reached through the test project's InternalsVisibleTo, or through BindingFlags.NonPublic for private
    // members). These tests never connect to a server, never open a socket, start no thread, register nothing globally
    // and enter every EventContext scope with 'using'.
    public class NullableInternalEventsLoggingPoolsContractTests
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
        // "Type.Method(parameter)", "Type.Method()" (return)
        private static List<string> SweepAll(IEnumerable<Type> types, string[] nullable, ICollection<string> failures)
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
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(__context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures, nullable);
                    }

                    foreach (var parameter in method.GetParameters().Where(p => !IsValueByRef(p)))
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})", visited, failures, nullable);
                    }
                }
            }

            return visited;
        }

        // The implementer's members carry the interface's nullability, nested type arguments included (tuple elements of a
        // value-tuple result too) and the flow attributes (CS8764-CS8767/CS8633 otherwise).
        private static void AssertInterfaceParity(Type implementer, Type @interface)
        {
            var map = implementer.GetInterfaceMap(@interface);
            map.InterfaceMethods.Should().NotBeEmpty();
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

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                }
            }
        }

        // ---- Task 1: Core/Events internals ----

        // every type declared in the 7 net6.0+-visible Task 1 files (EventContext nests its 4 disposers); the 4
        // PerformanceCounters files are net472-only
        private static readonly Type[] __task1Types =
        {
            typeof(IEvent), typeof(EventType), typeof(EventPublisher), typeof(EventAggregator), typeof(EventContext),
            typeof(EventContext.FindOperationDisposer), typeof(EventContext.KillCursorsOperationDisposer),
            typeof(EventContext.OperationIdDisposer), typeof(EventContext.OperationNameDisposer),
            typeof(ClusterEnteredSelectionQueueEvent), typeof(TraceSourceEventHelper)
        };

        // the nullable reference positions (B5: the operation name and the kill-cursors namespace are null outside a scope,
        // the BeginOperation command names and the disposers' operation names accept null, and the internal selection-queue
        // event carries EventContext.OperationName, the twin of the public ClusterSelectingServerEvent; the 1f
        // IEventSubscriber shape on EventAggregator.TryGetEventHandler)
        private static readonly string[] __task1Nullable =
        {
            "EventAggregator.TryGetEventHandler(handler)",
            "EventContext.KillCursorsCollectionNamespace", "EventContext.OperationName",
            "EventContext.BeginOperation(commandName)", // both overloads
            "OperationIdDisposer..ctor(operationName)", "OperationNameDisposer..ctor(operationName)",
            "ClusterEnteredSelectionQueueEvent.OperationName", "ClusterEnteredSelectionQueueEvent..ctor(operationName)"
        };

        // B2: the publisher's handler cache holds null until an event type is first published; B5: the AsyncLocal slots
        private static readonly string[] __task1NullableNested =
        {
            "EventPublisher._eventHandlers nested Delegate is Nullable",
            "EventContext.__killCursorsCollectionNamespace nested CollectionNamespace is Nullable",
            "EventContext.__operationName nested String is Nullable"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task1Types, __task1Nullable, failures);

            failures.Should().BeEquivalentTo(__task1NullableNested);
            __task1Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task1Nullable.Contains(key)).Should().HaveCount(__task1Nullable.Length + 1); // BeginOperation(commandName) twice
            visited.Should().HaveCount(40); // every reference position of the 11 types (independent of the annotations), counted by hand:
            // EventPublisher 4, EventAggregator 4, EventContext 10, KillCursorsOperationDisposer 1, OperationIdDisposer 1,
            // OperationNameDisposer 1, ClusterEnteredSelectionQueueEvent 7, TraceSourceEventHelper 12; the other 3 types have none
        }

        [Fact]
        public void Task1_pins()
        {
            // B2: Delegate?[] cache, non-null sentinel and subscriber
            Field(typeof(EventPublisher), "_eventHandlers").ElementType.ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(EventPublisher), "__eventHandlerNull").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(EventPublisher).GetConstructors().Single());
            var publish = Methods(typeof(EventPublisher), "Publish").Single();
            NullableFlag(publish.GetParameters().Single(), 0).Should().Be(1, "Publish<TEvent> takes a bare TEvent (caller-chosen generic)");

            // the 1f IEventSubscriber shape: [NotNullWhen(true)] out Action<TEvent>? handler
            var tryGetEventHandler = Methods(typeof(EventAggregator), "TryGetEventHandler").Single();
            AssertParameters(tryGetEventHandler, "handler");
            FlowAttributes(tryGetEventHandler.GetParameters().Single()).Should().Equal("NotNullWhenAttribute(True)");
            foreach (var subscribe in Methods(typeof(EventAggregator), "Subscribe"))
            {
                AssertParameters(subscribe); // the subscriber is guarded; the handler is guarded by SingleEventSubscriber
            }

            // B5: EventContext
            Property(typeof(EventContext), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(EventContext), "OperationName").WriteState.Should().Be(NullabilityState.Nullable);
            Property(typeof(EventContext), "KillCursorsCollectionNamespace").ReadState.Should().Be(NullabilityState.Nullable);
            GenericArgumentStates(Field(typeof(EventContext), "__operationName")).Should().Equal(NullabilityState.Nullable);
            GenericArgumentStates(Field(typeof(EventContext), "__killCursorsCollectionNamespace")).Should().Equal(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(EventContext), "BeginKillCursors").Single()); // the only creator (AsyncCursor) passes its guarded namespace
            foreach (var beginOperation in Methods(typeof(EventContext), "BeginOperation").Where(m => m.GetParameters().Any(p => p.Name == "commandName")))
            {
                AssertParameters(beginOperation, "commandName");
            }

            AssertParameters(typeof(EventContext.OperationIdDisposer).GetConstructors().Single(), "operationName");
            AssertParameters(typeof(EventContext.OperationNameDisposer).GetConstructors().Single(), "operationName");
            AssertParameters(typeof(EventContext.KillCursorsOperationDisposer).GetConstructors().Single());

            // B5: the internal selection-queue event (its description and selector are non-null by creator evidence, Cluster.cs)
            Property(typeof(ClusterEnteredSelectionQueueEvent), "OperationName").ReadState.Should().Be(NullabilityState.Nullable);
            var queueEventConstructor = typeof(ClusterEnteredSelectionQueueEvent).GetConstructors().Single();
            AssertParameters(queueEventConstructor, "operationName");
            Param(queueEventConstructor, "clusterDescription").ReadState.Should().Be(NullabilityState.NotNull);

            // B7: Format(EndPoint) stays string (the TraceSource subscribers pass it to params object[] helpers)
            var formatEndPoint = Methods(typeof(TraceSourceEventHelper), "Format").Single(m => m.GetParameters().Single().ParameterType == typeof(EndPoint));
            Return(formatEndPoint).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(formatEndPoint);
        }

        [Fact]
        public void Task1_interface_parity()
        {
            AssertInterfaceParity(typeof(EventAggregator), typeof(IEventSubscriber));
        }

        [Fact]
        public void EventType_values_are_dense()
        {
            var values = Enum.GetValues(typeof(EventType)).Cast<int>().OrderBy(v => v).ToArray();

            values.Should().Equal(Enumerable.Range(0, values.Length)); // EventPublisher and the template cache index by it
        }

        [Fact]
        public void EventAggregator_TryGetEventHandler_returns_null_without_handlers_and_combines_handlers()
        {
            var subject = new EventAggregator();

            subject.TryGetEventHandler<CommandStartedEvent>(out var none).Should().BeFalse();
            none.Should().BeNull();

            var calls = new List<string>();
            subject.Subscribe<CommandStartedEvent>(_ => calls.Add("first"));
            subject.Subscribe<CommandStartedEvent>(_ => calls.Add("second"));

            subject.TryGetEventHandler<CommandStartedEvent>(out var handler).Should().BeTrue();
            handler(default);
            calls.Should().Equal("first", "second");
            subject.TryGetEventHandler<CommandSucceededEvent>(out var other).Should().BeFalse();
            other.Should().BeNull();
            Record.Exception(() => subject.Subscribe((IEventSubscriber)null)).Should().BeOfType<ArgumentNullException>();
        }

        [Fact]
        public void EventPublisher_publishes_nothing_without_handlers_and_caches_the_handler()
        {
            var empty = new EventPublisher(new EventAggregator());
            empty.IsEventTracked<CommandStartedEvent>().Should().BeFalse();
            Record.Exception(() => empty.Publish(default(CommandStartedEvent))).Should().BeNull();
            Record.Exception(() => empty.Publish(default(CommandStartedEvent))).Should().BeNull(); // the cached sentinel

            var count = 0;
            var aggregator = new EventAggregator();
            aggregator.Subscribe<CommandStartedEvent>(_ => count++);
            var subject = new EventPublisher(aggregator);
            subject.IsEventTracked<CommandStartedEvent>().Should().BeTrue();
            subject.Publish(default(CommandStartedEvent));
            subject.Publish(default(CommandStartedEvent));
            count.Should().Be(2);
            Record.Exception(() => new EventPublisher(null)).Should().BeOfType<ArgumentNullException>();
        }

        [Fact]
        public void EventContext_is_null_outside_a_scope_and_restores_null_after_it()
        {
            EventContext.OperationName.Should().BeNull();
            EventContext.OperationId.Should().NotHaveValue();
            EventContext.KillCursorsCollectionNamespace.Should().BeNull();

            using (EventContext.BeginOperation((string)null))
            {
                EventContext.OperationName.Should().BeNull();
            }

            using (EventContext.BeginOperation("find"))
            {
                EventContext.OperationName.Should().Be("find");
            }

            EventContext.OperationName.Should().BeNull();

            using (EventContext.BeginOperation(5, null))
            {
                EventContext.OperationId.Should().Be(5);
                EventContext.OperationName.Should().BeNull();
            }

            EventContext.OperationId.Should().NotHaveValue();
            EventContext.OperationName.Should().BeNull();

            var collectionNamespace = new CollectionNamespace("db", "coll");
            using (EventContext.BeginKillCursors(collectionNamespace))
            {
                EventContext.KillCursorsCollectionNamespace.Should().BeSameAs(collectionNamespace);
            }

            EventContext.KillCursorsCollectionNamespace.Should().BeNull();
        }

        [Fact]
        public void ClusterEnteredSelectionQueueEvent_accepts_a_null_operation_name()
        {
            var description = ClusterDescription.CreateInitial(new ClusterId(), directConnection: false);

            var subject = new ClusterEnteredSelectionQueueEvent(description, WritableServerSelector.Instance, null, null, TimeSpan.Zero);

            subject.OperationName.Should().BeNull();
            subject.ClusterDescription.Should().BeSameAs(description);
            subject.ClusterId.Should().Be(description.ClusterId);
        }

        [Fact]
        public void TraceSourceEventHelper_formats_a_DnsEndPoint_as_host_and_port()
        {
            TraceSourceEventHelper.Format(new DnsEndPoint("h", 1)).Should().Be("h:1");
            TraceSourceEventHelper.Format(new IPEndPoint(IPAddress.Loopback, 2)).Should().Be("127.0.0.1:2");
        }
    }
}
#endif
