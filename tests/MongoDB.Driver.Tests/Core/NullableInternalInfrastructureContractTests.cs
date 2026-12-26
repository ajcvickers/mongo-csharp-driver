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
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using FluentAssertions;
using MongoDB.Driver.Core.Misc;
using Xunit;

namespace MongoDB.Driver.Tests.Core
{
    // Contract tests for the nullable rollout of the Driver's internal infrastructure (Pass 2a: the root internals,
    // Support, Compression and Core/Misc): annotations that encode a deliberate decision must be visible through
    // reflection. Every type here is internal (reached through the test project's InternalsVisibleTo, or through
    // BindingFlags.NonPublic for private members). These tests never connect to a server, never query DNS, never
    // change environment variables and register nothing globally.
    public class NullableInternalInfrastructureContractTests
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

        // ---- Task 1: leaf Core/Misc utilities ----

        // every type declared in the 22 Task 1 files (OperatingSystemHelper.cs also declares OperatingSystemPlatform,
        // IdGenerator.cs also declares LongIdGenerator<T>, ReadAheadEnumerable.cs nests ReadAheadEnumerator)
        private static readonly Type[] __task1Types =
        {
            typeof(IClock), typeof(SystemClock), typeof(Metronome), typeof(IRandom), typeof(DefaultRandom), typeof(ThreadStaticRandom),
            typeof(FisherYatesShuffle), typeof(IdGenerator<>), typeof(LongIdGenerator<>), typeof(InterlockedInt32),
            typeof(ExponentiallyWeightedMovingAverage), typeof(MaxTimeHelper), typeof(ThreadHelper), typeof(OperatingSystemPlatform),
            typeof(OperatingSystemHelper), typeof(OppressiveLanguageConstants), typeof(ConnectionStringConversions), typeof(StringUtilities),
            typeof(StringBuilderExtensionMethods), typeof(TimeSpanParser), typeof(ToStringComparer<>), typeof(CachedEnumerable<>),
            typeof(ReadAheadEnumerable<>), typeof(ReadAheadEnumerable<>.ReadAheadEnumerator), typeof(ReferenceCounted<>)
        };

        // the nullable reference positions the sweep can see (unconstrained T? positions are pinned through NullableFlag):
        // ContainsNul and TryParse handle null; AppendIf forwards to StringBuilder.Append(string?); the thread-static
        // Random and the cached list start null; IEnumerator.Current is object? (the net6.0+ BCL interface shape)
        private static readonly string[] __task1Nullable =
        {
            "StringUtilities.ContainsNul(str)", "TimeSpanParser.TryParse(value)", "StringBuilderExtensionMethods.AppendIf(value)",
            "ThreadStaticRandom.__threadStaticRandom", "CachedEnumerable`1._cached", "ReadAheadEnumerator.System.Collections.IEnumerator.Current",
            "ReadAheadEnumerator.System.Collections.IEnumerator.get_Current()" // the explicit getter is not filtered by the "get_" prefix
        };

        // AppendFormatIf(..., params object?[] args): the elements are nullable (the StringBuilder.AppendFormat twin;
        // ServerDescription passes its nullable fields)
        private static readonly string[] __task1NullableNested =
        {
            "StringBuilderExtensionMethods.AppendFormatIf(args) nested Object is Nullable"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task1Types, __task1Nullable, failures);

            failures.Should().BeEquivalentTo(__task1NullableNested);
            __task1Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task1Nullable.Contains(key)).Should().HaveCount(__task1Nullable.Length);
            visited.Should().HaveCount(42); // every reference position of the 25 types (independent of the annotations), counted by hand:
            // SystemClock 1, Metronome 2, IRandom 2, DefaultRandom 3, ThreadStaticRandom 1, FisherYatesShuffle 1, OperatingSystemHelper 1,
            // OppressiveLanguageConstants 5, StringUtilities 1, StringBuilderExtensionMethods 7, TimeSpanParser 3, CachedEnumerable 5,
            // ReadAheadEnumerable 4, ReadAheadEnumerator 4, ReferenceCounted 2; the other 10 types have none
        }

        [Fact]
        public void Task1_pins()
        {
            var tryParse = Methods(typeof(TimeSpanParser), "TryParse").Single();
            AssertParameters(tryParse, "value");
            FlowAttributes(tryParse.GetParameters().Single(p => p.Name == "value")).Should().Equal("NotNullWhenAttribute(True)"); // the Guid.TryParse/SemanticVersion.TryParse shape
            AssertParameters(Methods(typeof(TimeSpanParser), "Parse").Single()); // null throws FormatException
            Return(Methods(typeof(TimeSpanParser), "ToString").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            AssertParameters(Methods(typeof(StringUtilities), "ContainsNul").Single(), "str");
            AssertParameters(Methods(typeof(StringBuilderExtensionMethods), "AppendIf").Single(), "value");
            var appendFormatIf = Methods(typeof(StringBuilderExtensionMethods), "AppendFormatIf").Single();
            AssertParameters(appendFormatIf);
            Param(appendFormatIf, "args").ElementType.ReadState.Should().Be(NullabilityState.Nullable);

            Field(typeof(SystemClock), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(DefaultRandom), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(ThreadStaticRandom), "__threadStaticRandom").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(typeof(Metronome).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single());

            // Q3: ToStringComparer<T>.Compare(T? x, T? y), the net6.0+ IComparer<T> shape (raw flag: unconstrained T)
            var compare = Methods(typeof(ToStringComparer<>), "Compare").Single();
            NullableFlag(compare.GetParameters()[0], 0).Should().Be(2, "x is T?");
            NullableFlag(compare.GetParameters()[1], 0).Should().Be(2, "y is T?");

            // Q3: the read-ahead enumerator's T? fields and bare T Current
            var enumerator = typeof(ReadAheadEnumerable<>.ReadAheadEnumerator);
            const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
            NullableFlag(enumerator.GetField("_current", instance), 0).Should().Be(2, "_current is T?");
            NullableFlag(enumerator.GetField("_next", instance), 0).Should().Be(2, "_next is T?");
            var current = enumerator.GetProperty("Current").GetMethod;
            NullableFlag(current.ReturnParameter, 0).Should().Be(1, "Current is a bare T");

            // CachedEnumerable<T>._cached is IReadOnlyList<T>? (null until the first enumeration)
            Field(typeof(CachedEnumerable<>), "_cached").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(typeof(CachedEnumerable<>).GetConstructors().Single());

            // ReferenceCounted<T>: the guarded instance and release delegate are non-null
            foreach (var constructor in typeof(ReferenceCounted<>).GetConstructors())
            {
                AssertParameters(constructor);
                NullableFlag(constructor.GetParameters()[0], 0).Should().Be(1, "instance is a bare T");
            }
        }

        [Fact]
        public void Task1_interface_parity()
        {
            AssertInterfaceParity(typeof(SystemClock), typeof(IClock));
            AssertInterfaceParity(typeof(DefaultRandom), typeof(IRandom));
            AssertInterfaceParity(typeof(ToStringComparer<EndPoint>), typeof(IComparer<EndPoint>));
            AssertInterfaceParity(typeof(CachedEnumerable<string>), typeof(IEnumerable<string>));
            AssertInterfaceParity(typeof(ReadAheadEnumerable<string>), typeof(IEnumerable<string>));
            // the enumerator's IEnumerator.Current is pinned as object? by the sweep instead: reflection reads the BCL
            // IEnumerator.Current as Unknown, so a parity check against it cannot pass
        }

        [Fact]
        public void TimeSpanParser_TryParse_returns_false_for_null_or_empty_and_Parse_throws_FormatException_for_null()
        {
            TimeSpanParser.TryParse(null, out _).Should().BeFalse();
            TimeSpanParser.TryParse("", out _).Should().BeFalse();
            TimeSpanParser.TryParse("15ms", out var result).Should().BeTrue();
            result.Should().Be(TimeSpan.FromMilliseconds(15));

            Record.Exception(() => TimeSpanParser.Parse(null)).Should().BeOfType<FormatException>();
        }

        [Fact]
        public void ToStringComparer_orders_null_first()
        {
            var subject = new ToStringComparer<EndPoint>();
            var endPoint = new DnsEndPoint("localhost", 27017);

            subject.Compare(null, null).Should().Be(0);
            subject.Compare(null, endPoint).Should().Be(-1);
            subject.Compare(endPoint, null).Should().Be(1);
            subject.Compare(endPoint, new DnsEndPoint("localhost", 27017)).Should().Be(0);
        }

        [Fact]
        public void ReadAheadEnumerable_returns_null_elements_and_Current_throws_before_MoveNext()
        {
            new ReadAheadEnumerable<string>(new[] { "a", null }).ToList().Should().Equal("a", null);

            using var enumerator = new ReadAheadEnumerable<string>(new[] { "a" }).GetEnumerator();
            Record.Exception(() => enumerator.Current).Should().BeOfType<InvalidOperationException>();
            enumerator.MoveNext().Should().BeTrue();
            ((IEnumerator)enumerator).Current.Should().Be("a");
        }

        [Fact]
        public void CachedEnumerable_enumerates_the_source_once()
        {
            var count = 0;
            IEnumerable<int> Source()
            {
                count++;
                yield return 1;
                yield return 2;
            }

            var subject = new CachedEnumerable<int>(Source());

            subject.ToList().Should().Equal(1, 2);
            subject.ToList().Should().Equal(1, 2);
            count.Should().Be(1);
        }

        [Fact]
        public void StringUtilities_and_StringBuilderExtensionMethods_tolerate_null()
        {
            StringUtilities.ContainsNul(null).Should().BeFalse();
            StringUtilities.ContainsNul("a\0b").Should().BeTrue();

            new StringBuilder().AppendFormatIf(true, "{0}", (object)null).ToString().Should().Be("");
            new StringBuilder().AppendIf(true, null).ToString().Should().Be("");
            new StringBuilder().AppendIf(false, "x").ToString().Should().Be("");
        }

        [Fact]
        public void DefaultRandom_and_ThreadStaticRandom()
        {
            DefaultRandom.Instance.GenerateString(4, "ab").Should().HaveLength(4);
            ThreadStaticRandom.Next(1).Should().Be(0);
            SystemClock.Instance.UtcNow.Kind.Should().Be(DateTimeKind.Utc);
        }
    }
}
#endif
