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
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.ConnectionPools;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Events.Diagnostics;
using MongoDB.Driver.Core.Logging;
using MongoDB.Driver.Core.Servers;
using Moq;
using Xunit;
using DriverLoggerExtensions = MongoDB.Driver.Core.Logging.LoggerExtensions;
using DriverLoggerFactoryExtensions = MongoDB.Driver.Core.Logging.LoggerFactoryExtensions;
using ILoggerFactory = Microsoft.Extensions.Logging.ILoggerFactory;
using SemaphoreSlimSignalable = MongoDB.Driver.Core.Misc.SemaphoreSlimSignalable;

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

        // ---- Task 2: Core/Logging ----

        // every type declared in the 13 Task 2 files (the 6 StructuredLogTemplateProviders partial files declare one class,
        // which nests LogTemplateProvider); EventLogger<T> is swept as its generic definition
        private static readonly Type[] __task2Types =
        {
            typeof(EventLogFormattingOptions), typeof(LogCategoryHelper), typeof(EventLogger<>), typeof(DriverLoggerExtensions),
            typeof(LoggerFactoryCategoryDecorator), typeof(DriverLoggerFactoryExtensions), typeof(LoggingSettingsExtensions),
            typeof(StructuredLogTemplateProviders), typeof(StructuredLogTemplateProviders.LogTemplateProvider)
        };

        // the nullable reference positions: B1 (every object parameter of the structured-log GetParams overloads and of the
        // LoggerExtensions helpers: a null host, boxed nullable ids, a null operation name or a null formatted value is
        // logged as null), the private format helpers (null in, null out) and GetCheckoutFailedReason (unknown reason),
        // the optional template extractor (B2), B3 (EventLogger collaborators and the exception), B4 (logging extension
        // receivers and results)
        private static readonly string[] __task2Nullable =
        {
            "StructuredLogTemplateProviders.GetParams(message)",
            "StructuredLogTemplateProviders.GetParams(arg1)", "StructuredLogTemplateProviders.GetParams(arg2)",
            "StructuredLogTemplateProviders.GetParams(arg3)", "StructuredLogTemplateProviders.GetParams(arg4)",
            "StructuredLogTemplateProviders.GetParams(arg5)", "StructuredLogTemplateProviders.GetParams(arg6)",
            "StructuredLogTemplateProviders.GetParams(arg7)",
            "StructuredLogTemplateProviders.GetParamsOmitNull(arg1)", "StructuredLogTemplateProviders.GetParamsOmitNull(arg2)",
            "StructuredLogTemplateProviders.GetParamsOmitNull(arg3)", "StructuredLogTemplateProviders.GetParamsOmitNull(arg4)",
            "StructuredLogTemplateProviders.GetParamsOmitNull(arg5)", "StructuredLogTemplateProviders.GetParamsOmitNull(arg6)",
            "StructuredLogTemplateProviders.GetParamsOmitNull(arg7)", "StructuredLogTemplateProviders.GetParamsOmitNull(ommitableParam)",
            "StructuredLogTemplateProviders.DocumentToString()", "StructuredLogTemplateProviders.DocumentToString(document)",
            "StructuredLogTemplateProviders.FormatException()", "StructuredLogTemplateProviders.FormatException(exception)",
            "StructuredLogTemplateProviders.FormatCommandException()", "StructuredLogTemplateProviders.FormatCommandException(exception)",
            "StructuredLogTemplateProviders.GetCheckoutFailedReason()",
            "LogTemplateProvider.TemplateExtractor", "LogTemplateProvider..ctor(templateExtractor)",
            "EventLogger`1._eventPublisher", "EventLogger`1._logger", "EventLogger`1.Logger",
            "EventLogger`1..ctor(eventSubscriber)", "EventLogger`1..ctor(logger)", "EventLogger`1..ctor(eventLogFormattingOptions)",
            "EventLogger`1.LogAndPublish(exception)", "EventLogger`1.Log(exception)",
            "LoggerExtensions.ToEventLogger(logger)", "LoggerExtensions.ToEventLogger(eventSubscriber)", // both overloads
            "LoggerExtensions.LogDebug(arg1)", "LoggerExtensions.LogTrace(arg1)",
            "LoggerFactoryExtensions.CreateEventLogger(loggerFactory)", "LoggerFactoryExtensions.CreateEventLogger(eventSubscriber)",
            "LoggingSettingsExtensions.ToInternalLoggerFactory()", "LoggingSettingsExtensions.ToInternalLoggerFactory(loggingSettings)",
            "LoggingSettingsExtensions.CreateLogger()", "LoggingSettingsExtensions.CreateLogger(loggingSettings)"
        };

        // B1: the object?[] parameter arrays (results and the EventLogger.Log argument; the private extractor delegates are
        // pinned by their raw flags in Task2_pins)
        private static readonly string[] __task2NullableNested =
        {
            "StructuredLogTemplateProviders.GetParams() nested Object is Nullable",
            "StructuredLogTemplateProviders.GetParamsOmitNull() nested Object is Nullable",
            "LogTemplateProvider.GetParams() nested Object is Nullable",
            "EventLogger`1.Log(params) nested Object is Nullable"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task2Types, __task2Nullable, failures);

            // NullabilityInfoContext misreads the type arguments that follow the struct-constrained TEvent in the three private
            // registration delegates (the compiler emits a 0 byte for TEvent; the result is TFM-variable), so their nested
            // positions are pinned by the raw NullableAttribute bytes in Task2_pins instead
            failures.RemoveAll(f => f.StartsWith("StructuredLogTemplateProviders.AddTemplateProvider(extractor) nested") ||
                f.StartsWith("StructuredLogTemplateProviders.AddTemplateProvider(templateExtractor) nested") ||
                f.StartsWith("StructuredLogTemplateProviders.AddTemplate(extractor) nested"));
            failures.Distinct().Should().BeEquivalentTo(__task2NullableNested);
            failures.Should().HaveCount(21); // GetParams 16 overloads, GetParamsOmitNull 2, LogTemplateProvider.GetParams 2, Log 1
            __task2Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task2Nullable.Contains(key)).Should().HaveCount(95); // 66 GetParams/GetParamsOmitNull object parameters,
            // 7 format-helper positions, 2 LogTemplateProvider, 8 EventLogger, 6 LoggerExtensions, 2 LoggerFactoryExtensions, 4 LoggingSettingsExtensions
            visited.Should().HaveCount(263); // every reference position of the 9 types (independent of the annotations), counted by hand:
            // LogCategoryHelper 10, EventLogger 12, LoggerExtensions 29, LoggerFactoryCategoryDecorator 8, LoggerFactoryExtensions 3,
            // LoggingSettingsExtensions 4, StructuredLogTemplateProviders 186 (42 fields, 106 in the 18 GetParams/GetParamsOmitNull
            // overloads, 38 in the other methods), LogTemplateProvider 11; EventLogFormattingOptions has none
        }

        [Fact]
        public void Task2_pins()
        {
            // B1: every object parameter of the 13 files is object? (69: 66 in the GetParams/GetParamsOmitNull overloads,
            // 3 LoggerExtensions arg1), and every GetParams result is object?[]
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var objectParameters = __task2Types
                .SelectMany(t => t.GetMethods(flags))
                .SelectMany(m => m.GetParameters())
                .Where(p => p.ParameterType == typeof(object))
                .ToArray();
            objectParameters.Should().HaveCount(69);
            objectParameters.Should().OnlyContain(p => __context.Create(p).ReadState == NullabilityState.Nullable);
            var paramsResults = Methods(typeof(StructuredLogTemplateProviders), "GetParams")
                .Concat(Methods(typeof(StructuredLogTemplateProviders), "GetParamsOmitNull"))
                .Concat(Methods(typeof(StructuredLogTemplateProviders.LogTemplateProvider), "GetParams"))
                .ToArray();
            paramsResults.Should().HaveCount(20);
            foreach (var method in paramsResults)
            {
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
                Return(method).ElementType.ReadState.Should().Be(NullabilityState.Nullable, $"{method.Name} returns object?[]");
            }

            // B1: the private extractor delegates are Func<TEvent, EventLogFormattingOptions, object?[]> (raw bytes: Func 1,
            // TEvent 0, EventLogFormattingOptions 1, array 1, element 2) and Func<TEvent, EventLogFormattingOptions, TArg, object?[]>
            // (TArg 1 between them); the template extractor is Func<TEvent, LogTemplateProvider, string> (all 1)
            var addTemplateProviders = Methods(typeof(StructuredLogTemplateProviders), "AddTemplateProvider").Where(m => m.GetParameters().Any(p => p.Name == "extractor")).ToArray();
            addTemplateProviders.Should().HaveCount(2);
            foreach (var method in addTemplateProviders)
            {
                var extractor = method.GetParameters().Single(p => p.Name == "extractor");
                Enumerable.Range(0, 5).Select(i => NullableFlag(extractor, i)).Should().Equal(new byte[] { 1, 0, 1, 1, 2 }, "AddTemplateProvider extractor returns object?[]");
                var templateExtractor = method.GetParameters().SingleOrDefault(p => p.Name == "templateExtractor");
                if (templateExtractor != null)
                {
                    Enumerable.Range(0, 4).Select(i => NullableFlag(templateExtractor, i)).Should().Equal(new byte[] { 1, 0, 1, 1 });
                }
            }

            var addTemplateExtractor = Methods(typeof(StructuredLogTemplateProviders), "AddTemplate").Single().GetParameters().Single(p => p.Name == "extractor");
            Enumerable.Range(0, 6).Select(i => NullableFlag(addTemplateExtractor, i)).Should().Equal(new byte[] { 1, 0, 1, 1, 1, 2 }, "AddTemplate extractor returns object?[]");

            // B2: the template-provider table has non-null elements; the template extractor is optional
            Field(typeof(StructuredLogTemplateProviders), "__eventTemplateProviders").ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(StructuredLogTemplateProviders), "GetTemplateProvider").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            var providerConstructor = typeof(StructuredLogTemplateProviders.LogTemplateProvider).GetConstructors().Single();
            AssertParameters(providerConstructor, "templateExtractor");
            Property(typeof(StructuredLogTemplateProviders.LogTemplateProvider), "TemplateExtractor").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(StructuredLogTemplateProviders.LogTemplateProvider), "ParametersExtractor").ReadState.Should().Be(NullabilityState.NotNull);

            // the private format helpers: null in, null out (row 67: no NotNullIfNotNull, every result lands in an object?[])
            foreach (var name in new[] { "DocumentToString", "FormatException", "FormatCommandException" })
            {
                var helper = Methods(typeof(StructuredLogTemplateProviders), name).Single();
                Return(helper).ReadState.Should().Be(NullabilityState.Nullable, name);
                FlowAttributes(helper.ReturnParameter).Should().BeEmpty(name);
                AssertParameters(helper, helper.GetParameters()[0].Name);
            }

            Return(Methods(typeof(StructuredLogTemplateProviders), "GetCheckoutFailedReason").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            var truncate = Methods(typeof(StructuredLogTemplateProviders), "TruncateIfNeeded").Single();
            Return(truncate).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(truncate);

            // B3: EventLogger<T> collaborators are nullable; Empty is not; LogAndPublish's exception is optional
            var eventLogger = typeof(EventLogger<>);
            AssertParameters(eventLogger.GetConstructors().Single(), "eventSubscriber", "logger", "eventLogFormattingOptions");
            Field(eventLogger, "_eventPublisher").ReadState.Should().Be(NullabilityState.Nullable);
            Field(eventLogger, "_logger").ReadState.Should().Be(NullabilityState.Nullable);
            Field(eventLogger, "_eventLogFormattingOptions").ReadState.Should().Be(NullabilityState.NotNull);
            Property(eventLogger, "Logger").ReadState.Should().Be(NullabilityState.Nullable);
            Property(eventLogger, "Empty").ReadState.Should().Be(NullabilityState.NotNull);
            NullableFlag(eventLogger.GetField("_logger", flags), 0).Should().Be(2, "ILogger<T>? _logger");
            NullableFlag(eventLogger.GetConstructors().Single().GetParameters().Single(p => p.Name == "logger"), 0).Should().Be(2, "ILogger<T>? logger");
            var logAndPublishWithException = Methods(eventLogger, "LogAndPublish").Single(m => m.GetParameters().Any(p => p.Name == "exception"));
            AssertParameters(logAndPublishWithException, "exception");
            var logAndPublishWithArg = Methods(eventLogger, "LogAndPublish").Single(m => m.GetGenericArguments().Length == 2);
            NullableFlag(logAndPublishWithArg.GetParameters().Single(p => p.Name == "arg"), 0).Should().Be(1, "LogAndPublish<TEvent, TArg> takes a bare TArg (caller-chosen generic)");
            var log = Methods(eventLogger, "Log").Single();
            AssertParameters(log, "exception");
            Param(log, "params").ElementType.ReadState.Should().Be(NullabilityState.Nullable);

            // B4: logging extension receivers and results
            foreach (var name in new[] { "ToInternalLoggerFactory", "CreateLogger" })
            {
                var extension = Methods(typeof(LoggingSettingsExtensions), name).Single();
                AssertParameters(extension, "loggingSettings");
                Return(extension).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            var createEventLogger = Methods(typeof(DriverLoggerFactoryExtensions), "CreateEventLogger").Single();
            AssertParameters(createEventLogger, "loggerFactory", "eventSubscriber");
            Return(createEventLogger).ReadState.Should().Be(NullabilityState.NotNull);
            var toEventLoggers = Methods(typeof(DriverLoggerExtensions), "ToEventLogger");
            toEventLoggers.Should().HaveCount(2);
            foreach (var toEventLogger in toEventLoggers)
            {
                AssertParameters(toEventLogger, toEventLogger.GetParameters().Select(p => p.Name).ToArray()); // DnsMonitor passes a null logger without a factory
                Return(toEventLogger).ReadState.Should().Be(NullabilityState.NotNull);
            }

            // LogDebug/LogTrace dereference the logger; message, format and the ids are non-null; arg1 is object? (B1)
            foreach (var method in Methods(typeof(DriverLoggerExtensions), "LogDebug").Concat(Methods(typeof(DriverLoggerExtensions), "LogTrace")))
            {
                AssertParameters(method, method.GetParameters().Any(p => p.Name == "arg1") ? new[] { "arg1" } : Array.Empty<string>());
            }

            // LogCategoryHelper and the decorator are non-null in and out
            var decorate = Methods(typeof(LogCategoryHelper), "DecorateCategoryName").Single();
            AssertParameters(decorate);
            Return(decorate).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(LogCategoryHelper), "GetCategoryName").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(LoggerFactoryCategoryDecorator).GetConstructors().Single());
            Return(Methods(typeof(LoggerFactoryCategoryDecorator), "CreateLogger").Single()).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void StructuredLogTemplateProviders_has_a_provider_for_every_EventType()
        {
            foreach (EventType eventType in Enum.GetValues(typeof(EventType)))
            {
                StructuredLogTemplateProviders.GetTemplateProvider(eventType).Should().NotBeNull(eventType.ToString()); // EventLogger dereferences it
            }
        }

        [Fact]
        public void StructuredLogTemplateProviders_GetParams_logs_a_null_host_for_an_unknown_EndPoint()
        {
            var serverId = new ServerId(new ClusterId(1), new UnknownEndPoint());

            var result = StructuredLogTemplateProviders.GetParams(serverId, "m");

            result.Should().Equal(1, null, 0, "m");
        }

        [Fact]
        public void StructuredLogTemplateProviders_format_helpers_return_null_for_null()
        {
            var options = new EventLogFormattingOptions(10);
            foreach (var name in new[] { "DocumentToString", "FormatException", "FormatCommandException" })
            {
                var helper = Methods(typeof(StructuredLogTemplateProviders), name).Single();
                helper.Invoke(null, new object[] { null, options }).Should().BeNull(name);
            }

            var getCheckoutFailedReason = Methods(typeof(StructuredLogTemplateProviders), "GetCheckoutFailedReason").Single();
            getCheckoutFailedReason.Invoke(null, new object[] { (ConnectionCheckOutFailedReason)99 }).Should().BeNull();
            getCheckoutFailedReason.Invoke(null, new object[] { ConnectionCheckOutFailedReason.PoolClosed }).Should().Be("Connection pool was closed");
            var formatException = Methods(typeof(StructuredLogTemplateProviders), "FormatException").Single();
            ((string)formatException.Invoke(null, new object[] { new Exception("a long message"), options })).Should().EndWith("...").And.HaveLength(13);
        }

        [Fact]
        public void LogCategoryHelper_guards_the_category_name_and_decorates_driver_categories()
        {
            Record.Exception(() => LogCategoryHelper.DecorateCategoryName(null)).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => LogCategoryHelper.DecorateCategoryName("")).Should().BeOfType<ArgumentException>();
            LogCategoryHelper.GetCategoryName<LogCategories.Command>().Should().Be("MongoDB.Command");
            LogCategoryHelper.DecorateCategoryName("Other.Category").Should().Be("Other.Category");
        }

        [Fact]
        public void Logging_extensions_return_null_without_a_logger_factory()
        {
            LoggingSettingsExtensions.ToInternalLoggerFactory(null).Should().BeNull();
            new LoggingSettings().ToInternalLoggerFactory().Should().BeNull();
            LoggingSettingsExtensions.CreateLogger<LogCategories.Client>(null).Should().BeNull();
            DriverLoggerFactoryExtensions.CreateEventLogger<LogCategories.Command>((ILoggerFactory)null, null).Logger.Should().BeNull();
            DriverLoggerExtensions.ToEventLogger<LogCategories.Command>(null, null).Logger.Should().BeNull();
        }

        [Fact]
        public void EventLogger_Empty_tracks_nothing_and_publishes_nothing()
        {
            var subject = EventLogger<LogCategories.Command>.Empty;

            subject.Logger.Should().BeNull();
            subject.IsEventTracked<CommandStartedEvent>().Should().BeFalse();
            Record.Exception(() => subject.LogAndPublish(default(CommandStartedEvent))).Should().BeNull();
            Record.Exception(() => subject.LogAndPublish(null, default(CommandStartedEvent))).Should().BeNull();
        }

        [Fact]
        public void EventLogFormattingOptions_guards_the_size()
        {
            Record.Exception(() => new EventLogFormattingOptions(-1)).Should().BeOfType<ArgumentOutOfRangeException>();
            new EventLogFormattingOptions(0).MaxDocumentSize.Should().Be(0);
        }

        // ---- Task 3: Core/ConnectionPools ----

        private static readonly Type __acquireConnectionHelperType = typeof(ExclusiveConnectionPool).GetNestedType("AcquireConnectionHelper", BindingFlags.NonPublic);
        private static readonly Type __acquiredConnectionType = typeof(ExclusiveConnectionPool).GetNestedType("AcquiredConnection", BindingFlags.NonPublic);
        private static readonly Type __serviceStateType = typeof(ServiceStates).GetNestedType("ServiceState", BindingFlags.NonPublic);

        // every type declared in the 8 Task 3 files (the two ExclusiveConnectionPool partial files declare one class, which
        // nests State, PoolState, PooledConnection, ListConnectionHolder, ConnectionCreator and the private
        // AcquireConnectionHelper and AcquiredConnection; ServiceStates nests the private ServiceState)
        private static readonly Type[] __task3Types =
        {
            typeof(CheckOutReason), typeof(ICheckOutReasonTracker), typeof(CheckOutReasonCounter),
            typeof(ServiceStates), __serviceStateType,
            typeof(IConnectionPool), typeof(IConnectionExceptionHandler), typeof(IConnectionPoolFactory),
            typeof(MaintenanceHelper), typeof(MaintenanceExecutingContext),
            typeof(ExclusiveConnectionPool), typeof(ExclusiveConnectionPool.State), typeof(ExclusiveConnectionPool.PoolState),
            __acquireConnectionHelperType, typeof(ExclusiveConnectionPool.PooledConnection), __acquiredConnectionType,
            typeof(ExclusiveConnectionPool.ListConnectionHolder), typeof(ExclusiveConnectionPool.ConnectionCreator),
            typeof(ExclusiveConnectionPoolFactory)
        };

        // the nullable reference positions: B8 (a pooled or acquired connection forwards the wrapped connection's
        // description, which BinaryConnection leaves null until Open completes, and the two private helpers that read
        // description?.ServiceId), the holder's Acquire (no reusable connection), the connection creator's connection (null
        // until StartCreating), the maintenance helper's context and thread (null until Start; the thread is null again after
        // Stop), B4 (the logger factory is null without logging settings) and, since Pass 2c Task 2, the forwarded
        // messageEncoderSettings (IConnection takes MessageEncoderSettings?: the hello and getLastError protocols pass null)
        private static readonly string[] __task3Nullable =
        {
            "PooledConnection.Description", "AcquiredConnection.Description",
            "PooledConnection.SetEffectiveGenerationIfRequired(description)", "ConnectionCreator.FinishCreating(description)",
            "ListConnectionHolder.Acquire()",
            "ConnectionCreator._connection",
            "MaintenanceHelper._maintenanceExecutingContext", "MaintenanceHelper._maintenanceThread",
            "ExclusiveConnectionPoolFactory._loggerFactory", "ExclusiveConnectionPoolFactory..ctor(loggerFactory)",
            "PooledConnection.ReceiveMessage(messageEncoderSettings)", "PooledConnection.ReceiveMessageAsync(messageEncoderSettings)",
            "PooledConnection.SendMessage(messageEncoderSettings)", "PooledConnection.SendMessageAsync(messageEncoderSettings)",
            "AcquiredConnection.ReceiveMessage(messageEncoderSettings)", "AcquiredConnection.ReceiveMessageAsync(messageEncoderSettings)",
            "AcquiredConnection.SendMessage(messageEncoderSettings)", "AcquiredConnection.SendMessageAsync(messageEncoderSettings)"
        };

        [Fact]
        public void Task3_reflection_sweep()
        {
            __acquireConnectionHelperType.Should().NotBeNull();
            __acquiredConnectionType.Should().NotBeNull();
            __serviceStateType.Should().NotBeNull();
            var failures = new List<string>();
            var visited = SweepAll(__task3Types, __task3Nullable, failures);

            failures.Should().BeEmpty();
            __task3Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task3Nullable.Contains(key)).Should().HaveCount(__task3Nullable.Length);
            visited.Should().HaveCount(173); // every reference position of the 19 types (independent of the annotations), counted by hand:
            // ServiceStates 2, IConnectionPool 5, IConnectionExceptionHandler 1, IConnectionPoolFactory 4, MaintenanceHelper 6,
            // MaintenanceExecutingContext 2, ExclusiveConnectionPool 32 (13 fields, 3 properties, 10 in methods, 6 constructor),
            // PoolState 4, AcquireConnectionHelper 14, PooledConnection 32, AcquiredConnection 29, ListConnectionHolder 13,
            // ConnectionCreator 17, ExclusiveConnectionPoolFactory 12; CheckOutReason, ICheckOutReasonTracker,
            // CheckOutReasonCounter, ServiceState and State have none (the compiler-generated local functions are pinned in Task3_pins)
        }

        [Fact]
        public void Task3_pins()
        {
            // B8: the pooled and acquired connections forward a description that is null before Open completes
            Property(typeof(ExclusiveConnectionPool.PooledConnection), "Description").ReadState.Should().Be(NullabilityState.Nullable);
            Property(__acquiredConnectionType, "Description").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(ExclusiveConnectionPool.PooledConnection), "SetEffectiveGenerationIfRequired").Single(), "description");
            AssertParameters(Methods(typeof(ExclusiveConnectionPool.ConnectionCreator), "FinishCreating").Single(), "description");
            AssertParameters(typeof(ExclusiveConnectionPool.PooledConnection).GetConstructors().Single()); // the only creator, CreateNewConnection, passes non-null
            AssertParameters(__acquiredConnectionType.GetConstructors().Single());
            foreach (var name in new[] { "ReceiveMessage", "ReceiveMessageAsync", "SendMessage", "SendMessageAsync" })
            {
                // Pass 2c Task 2: the handles forward IConnection's MessageEncoderSettings? (null from the hello and getLastError protocols)
                AssertParameters(Methods(typeof(ExclusiveConnectionPool.PooledConnection), name).Single(), "messageEncoderSettings");
                AssertParameters(Methods(__acquiredConnectionType, name).Single(), "messageEncoderSettings");
            }

            // the holder returns null when no pooled connection can be reused
            Return(Methods(typeof(ExclusiveConnectionPool.ListConnectionHolder), "Acquire").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(typeof(ExclusiveConnectionPool.ListConnectionHolder).GetConstructors().Single());

            // the connection creator: _connection is null until StartCreating, which carries [MemberNotNull(_connection)]
            Field(typeof(ExclusiveConnectionPool.ConnectionCreator), "_connection").ReadState.Should().Be(NullabilityState.Nullable);
            var startCreating = Methods(typeof(ExclusiveConnectionPool.ConnectionCreator), "StartCreating").Single();
            startCreating.CustomAttributes
                .Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis")
                .Select(a => a.AttributeType.Name + "(" + string.Join(",", a.ConstructorArguments.Select(c => c.Value)) + ")")
                .Should().Equal("MemberNotNullAttribute(_connection)");
            foreach (var name in new[] { "CreateOpened", "CreateOpenedOrReuse", "CreateOpenedOrReuseAsync", "CreateOpenedInternal", "CreateOpenedInternalAsync" })
            {
                Return(Methods(typeof(ExclusiveConnectionPool.ConnectionCreator), name).Single()).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            // the maintenance helper: context and thread are null until Start; IsRunning carries no flow attribute; the
            // ParameterizedThreadStart local function takes object? (the net6.0+ delegate shape)
            Field(typeof(MaintenanceHelper), "_maintenanceExecutingContext").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(MaintenanceHelper), "_maintenanceThread").ReadState.Should().Be(NullabilityState.Nullable);
            typeof(MaintenanceHelper).GetProperty("IsRunning").GetMethod.CustomAttributes
                .Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis").Should().BeEmpty();
            var threadStart = typeof(MaintenanceHelper).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Single(m => m.Name.Contains("g__ThreadStart"));
            Param(threadStart, "maintenanceExecutingContextObj").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(MaintenanceHelper), "RunMaintenance").Single());
            AssertParameters(typeof(MaintenanceHelper).GetConstructors().Single());

            // B4: the factory's logger factory is optional; the other collaborators are guarded
            var factoryConstructor = typeof(ExclusiveConnectionPoolFactory).GetConstructors().Single();
            AssertParameters(factoryConstructor, "loggerFactory");
            Field(typeof(ExclusiveConnectionPoolFactory), "_loggerFactory").ReadState.Should().Be(NullabilityState.Nullable);
            var createConnectionPool = Methods(typeof(ExclusiveConnectionPoolFactory), "CreateConnectionPool").Single();
            AssertParameters(createConnectionPool);
            Return(createConnectionPool).ReadState.Should().Be(NullabilityState.NotNull);

            // the pool, its state and the interfaces are non-null throughout
            AssertParameters(typeof(ExclusiveConnectionPool).GetConstructors().Single());
            AssertParameters(typeof(ExclusiveConnectionPool.PoolState).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single()); // EndPointHelper.ToString
            Return(Methods(typeof(IConnectionPool), "AcquireConnection").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(IConnectionExceptionHandler), "HandleExceptionOnOpen").Single());
        }

        [Fact]
        public void Task3_interface_parity()
        {
            AssertInterfaceParity(typeof(ExclusiveConnectionPool), typeof(IConnectionPool));
            AssertInterfaceParity(typeof(ExclusiveConnectionPoolFactory), typeof(IConnectionPoolFactory));
            AssertInterfaceParity(typeof(ExclusiveConnectionPool.PooledConnection), typeof(ICheckOutReasonTracker));
            AssertInterfaceParity(__acquiredConnectionType, typeof(ICheckOutReasonTracker));

            // Pass 2c: IConnection is annotated (C1 Description, Task 2 MessageEncoderSettings?), so the handles are checked against it too
            AssertInterfaceParity(typeof(ExclusiveConnectionPool.PooledConnection), typeof(IConnection));
            AssertInterfaceParity(__acquiredConnectionType, typeof(IConnection));
            AssertInterfaceParity(__acquiredConnectionType, typeof(IConnectionHandle));
        }

        [Fact]
        public void ServiceStates_and_CheckOutReasonCounter_tolerate_a_missing_service_id_and_reason()
        {
            new ServiceStates().TryGetGeneration(null, out var generation).Should().BeFalse();
            generation.Should().Be(0);

            var counter = new CheckOutReasonCounter();
            Record.Exception(() => counter.Decrement(null)).Should().BeNull();
            counter.GetCheckOutsCount(CheckOutReason.Cursor).Should().Be(0);
            counter.GetCheckOutsCount(CheckOutReason.Transaction).Should().Be(0);
        }

        [Fact]
        public void ListConnectionHolder_Acquire_returns_null_when_empty()
        {
            using var semaphore = new SemaphoreSlimSignalable(1);
            var subject = new ExclusiveConnectionPool.ListConnectionHolder(EventLogger<LogCategories.Connection>.Empty, semaphore);

            subject.Acquire().Should().BeNull();
            subject.Count.Should().Be(0);
        }

        [Fact]
        public void MaintenanceHelper_never_started_is_not_running_and_stops_and_disposes_quietly()
        {
            var pool = CreateUninitializedPool();
            try
            {
                var subject = new MaintenanceHelper(pool, TimeSpan.FromMinutes(1)); // never started: no thread

                subject.IsRunning.Should().BeFalse();
                Record.Exception(() => subject.Stop(null)).Should().BeNull();
                subject.IsRunning.Should().BeFalse();
                Record.Exception(() => subject.Dispose()).Should().BeNull(); // once: a second Dispose would cancel a disposed token source
            }
            finally
            {
                pool.Dispose();
            }
        }

        [Fact]
        public void ExclusiveConnectionPoolFactory_creates_a_pool_without_a_logger_factory()
        {
            var subject = new ExclusiveConnectionPoolFactory(new ConnectionPoolSettings(), Mock.Of<IConnectionFactory>(), new EventAggregator(), null);

            var pool = subject.CreateConnectionPool(new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017)), new DnsEndPoint("localhost", 27017), Mock.Of<IConnectionExceptionHandler>());
            try
            {
                pool.Should().BeOfType<ExclusiveConnectionPool>(); // never initialized: no maintenance thread, no connection
                pool.Generation.Should().Be(0);
            }
            finally
            {
                pool.Dispose();
            }
        }

        [Fact]
        public void ConnectionCreator_disposes_without_a_connection_and_PooledConnection_forwards_a_null_description()
        {
            var pool = CreateUninitializedPool();
            try
            {
                Record.Exception(() => new ExclusiveConnectionPool.ConnectionCreator(pool).Dispose()).Should().BeNull();

                // B8: a connection that was never opened has no description (a Moq IConnection stands in for BinaryConnection)
                var connection = new Mock<IConnection>();
                connection.SetupGet(c => c.Description).Returns((ConnectionDescription)null);
                var subject = new ExclusiveConnectionPool.PooledConnection(pool, connection.Object);

                subject.Description.Should().BeNull();
                subject.IsExpired.Should().BeFalse();
            }
            finally
            {
                pool.Dispose();
            }
        }

        // a pool that is never initialized (no maintenance thread, no connection); the caller disposes it
        private static ExclusiveConnectionPool CreateUninitializedPool() =>
            new ExclusiveConnectionPool(
                new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017)),
                new DnsEndPoint("localhost", 27017),
                new ConnectionPoolSettings(),
                Mock.Of<IConnectionFactory>(),
                Mock.Of<IConnectionExceptionHandler>(),
                EventLogger<LogCategories.Connection>.Empty);

        // an EndPoint type the driver does not know (GetHostAndPort yields a null host); never connected to
        private sealed class UnknownEndPoint : EndPoint
        {
        }
    }
}
#endif
