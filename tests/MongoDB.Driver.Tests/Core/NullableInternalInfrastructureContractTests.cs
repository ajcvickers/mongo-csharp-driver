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
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Configuration;
using MongoDB.Driver.Core;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
using MongoDB.Driver.Support;
using Xunit;
using SrvRecord = MongoDB.Driver.Core.Misc.SrvRecord;
using TxtRecord = MongoDB.Driver.Core.Misc.TxtRecord;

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

        // ---- Task 2: Core/Misc helpers read by annotated code ----

        // every type declared in the 10 Task 2 files (WireVersion.cs nests the private WireVersionInfo, EnvironmentVariableProvider.cs,
        // FileWrapper.cs and FileSystemProvider.cs also declare their interfaces, IDnsResolver.cs also declares SrvRecord and TxtRecord)
        private static readonly Type[] __task2Types =
        {
            typeof(ApplicationNameHelper), typeof(IReadOnlyDictionaryExtensions), typeof(ReplacementValidator), typeof(WireVersion),
            typeof(WireVersion).GetNestedType("WireVersionInfo", BindingFlags.NonPublic), typeof(ExceptionMapper),
            typeof(IEnvironmentVariableProvider), typeof(EnvironmentVariableProvider), typeof(IFile), typeof(FileWrapper),
            typeof(IFileSystemProvider), typeof(FileSystemProvider), typeof(SrvRecord), typeof(TxtRecord), typeof(IDnsResolver),
            typeof(DnsClientWrapper)
        };

        // the nullable reference positions the sweep can see (GetValueOrDefault's TValueResult? return is pinned through NullableFlag):
        // Q1 ApplicationNameHelper takes and returns string? (every caller stores into a string? slot) and its out message is null
        // when the name is valid; Q2 IsEquivalentTo/GetValueOrDefault test their dictionaries for null; the replacement validator
        // tolerates null (is BsonValue); an unknown wire version has no server version; the mapper returns null when nothing maps
        // and its command is optional; an unset environment variable is null; File.Exists takes [NotNullWhen(true)] string?
        private static readonly string[] __task2Nullable =
        {
            "ApplicationNameHelper.EnsureApplicationNameIsValid()", "ApplicationNameHelper.EnsureApplicationNameIsValid(applicationName)",
            "ApplicationNameHelper.IsApplicationNameValid(applicationName)", "ApplicationNameHelper.IsApplicationNameValid(message)",
            "IReadOnlyDictionaryExtensions.IsEquivalentTo(x)", "IReadOnlyDictionaryExtensions.IsEquivalentTo(y)",
            "IReadOnlyDictionaryExtensions.GetValueOrDefault(dictionary)", "ReplacementValidator.EnsureIsValidReplacement(replacement)",
            "WireVersion.ToServerVersion()", "ExceptionMapper.Map()", "ExceptionMapper.Map(response)", "ExceptionMapper.Map(writeConcernResult)",
            "ExceptionMapper.MapNotPrimaryOrNodeIsRecovering()", "ExceptionMapper.MapNotPrimaryOrNodeIsRecovering(command)",
            "IEnvironmentVariableProvider.GetEnvironmentVariable()", "EnvironmentVariableProvider.GetEnvironmentVariable()",
            "IFile.Exists(path)", "FileWrapper.Exists(path)"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task2Types, __task2Nullable, failures);

            failures.Should().BeEmpty();
            __task2Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task2Nullable.Contains(key)).Should().HaveCount(__task2Nullable.Length + 1); // "ExceptionMapper.Map()" is visited twice (both overloads)
            visited.Should().HaveCount(76); // every reference position of the 16 types (independent of the annotations), counted by hand:
            // ApplicationNameHelper 5, IReadOnlyDictionaryExtensions 4, ReplacementValidator 2, WireVersion 6, WireVersionInfo 1,
            // ExceptionMapper 12, IEnvironmentVariableProvider 2, EnvironmentVariableProvider 4, IFile 5, FileWrapper 5,
            // IFileSystemProvider 1, FileSystemProvider 2, SrvRecord 2, TxtRecord 2, IDnsResolver 8, DnsClientWrapper 15
        }

        [Fact]
        public void Task2_pins()
        {
            // Q1: string? in and out, no [return: NotNullIfNotNull]; the out message is non-null when the name is invalid
            var ensureApplicationNameIsValid = Methods(typeof(ApplicationNameHelper), "EnsureApplicationNameIsValid").Single();
            AssertParameters(ensureApplicationNameIsValid, "applicationName");
            Return(ensureApplicationNameIsValid).ReadState.Should().Be(NullabilityState.Nullable);
            FlowAttributes(ensureApplicationNameIsValid.ReturnParameter).Should().BeEmpty();
            var isApplicationNameValid = Methods(typeof(ApplicationNameHelper), "IsApplicationNameValid").Single();
            AssertParameters(isApplicationNameValid, "applicationName", "message");
            FlowAttributes(isApplicationNameValid.GetParameters().Single(p => p.Name == "message")).Should().Equal("NotNullWhenAttribute(False)");
            FlowAttributes(isApplicationNameValid.GetParameters().Single(p => p.Name == "applicationName")).Should().BeEmpty();

            // Q2: null-tolerant dictionaries; GetValueOrDefault returns TValueResult? (raw flag: unconstrained), not [return: MaybeNull]
            AssertParameters(Methods(typeof(IReadOnlyDictionaryExtensions), "IsEquivalentTo").Single(), "x", "y");
            var getValueOrDefault = Methods(typeof(IReadOnlyDictionaryExtensions), "GetValueOrDefault").Single();
            AssertParameters(getValueOrDefault, "dictionary");
            NullableFlag(getValueOrDefault.ReturnParameter, 0).Should().Be(2, "the result is TValueResult?");
            FlowAttributes(getValueOrDefault.ReturnParameter).Should().BeEmpty();

            AssertParameters(Methods(typeof(ReplacementValidator), "EnsureIsValidReplacement").Single(), "replacement");

            Return(Methods(typeof(WireVersion), "ToServerVersion").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Methods(typeof(WireVersion), "GetServerVersionForErrorMessage").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(WireVersion), "SupportedWireVersionRange").ReadState.Should().Be(NullabilityState.NotNull);

            var maps = Methods(typeof(ExceptionMapper), "Map");
            maps.Should().HaveCount(2);
            AssertParameters(maps.Single(m => m.GetParameters()[1].ParameterType == typeof(BsonDocument)), "response");
            AssertParameters(maps.Single(m => m.GetParameters()[1].ParameterType == typeof(WriteConcernResult)), "writeConcernResult");
            maps.Should().OnlyContain(m => Return(m).ReadState == NullabilityState.Nullable);
            var mapNotPrimary = Methods(typeof(ExceptionMapper), "MapNotPrimaryOrNodeIsRecovering").Single();
            AssertParameters(mapNotPrimary, "command"); // response is dereferenced
            Return(mapNotPrimary).ReadState.Should().Be(NullabilityState.Nullable);

            foreach (var type in new[] { typeof(IEnvironmentVariableProvider), typeof(EnvironmentVariableProvider) })
            {
                var getEnvironmentVariable = Methods(type, "GetEnvironmentVariable").Single();
                AssertParameters(getEnvironmentVariable); // Environment.GetEnvironmentVariable throws for a null name
                Return(getEnvironmentVariable).ReadState.Should().Be(NullabilityState.Nullable);
            }

            // IFile: Exists copies File.Exists([NotNullWhen(true)] string? path); ReadAllText(Async) throw for a null path
            foreach (var type in new[] { typeof(IFile), typeof(FileWrapper) })
            {
                var exists = Methods(type, "Exists").Single();
                AssertParameters(exists, "path");
                FlowAttributes(exists.GetParameters().Single()).Should().Equal("NotNullWhenAttribute(True)");
                AssertParameters(Methods(type, "ReadAllText").Single());
                AssertParameters(Methods(type, "ReadAllTextAsync").Single());
                GenericArgumentStates(Return(Methods(type, "ReadAllTextAsync").Single())).Should().Equal(NullabilityState.NotNull);
            }

            Property(typeof(TxtRecord), "Strings").GenericTypeArguments.Single().ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(DnsClientWrapper), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(FileSystemProvider), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(EnvironmentVariableProvider), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task2_interface_parity()
        {
            AssertInterfaceParity(typeof(EnvironmentVariableProvider), typeof(IEnvironmentVariableProvider));
            AssertInterfaceParity(typeof(FileSystemProvider), typeof(IFileSystemProvider));
            AssertInterfaceParity(typeof(FileWrapper), typeof(IFile));
            AssertInterfaceParity(typeof(DnsClientWrapper), typeof(IDnsResolver));
        }

        [Fact]
        public void ApplicationNameHelper_accepts_null_and_rejects_long_names()
        {
            ApplicationNameHelper.EnsureApplicationNameIsValid(null, "p").Should().BeNull();
            ApplicationNameHelper.IsApplicationNameValid(null, out var nullMessage).Should().BeTrue();
            nullMessage.Should().BeNull();

            var longName = new string('a', 129);
            ApplicationNameHelper.IsApplicationNameValid(longName, out var longMessage).Should().BeFalse();
            longMessage.Should().NotBeNull();
            Record.Exception(() => ApplicationNameHelper.EnsureApplicationNameIsValid(longName, "p")).Should().BeOfType<ArgumentException>();
        }

        [Fact]
        public void IReadOnlyDictionaryExtensions_tolerate_null_dictionaries()
        {
            IReadOnlyDictionary<string, object> dictionary = new Dictionary<string, object> { { "k", 1 } };

            IReadOnlyDictionaryExtensions.IsEquivalentTo<string, object>(null, null, object.Equals).Should().BeTrue();
            dictionary.IsEquivalentTo(null, object.Equals).Should().BeFalse();
            IReadOnlyDictionaryExtensions.IsEquivalentTo(null, dictionary, object.Equals).Should().BeFalse();

            IReadOnlyDictionaryExtensions.GetValueOrDefault<string, string, object>(null, "k").Should().BeNull();
            dictionary.GetValueOrDefault<string, string, object>("k").Should().BeNull(); // mistyped value
            dictionary.GetValueOrDefault<bool?, string, object>("k").Should().NotHaveValue(); // mistyped value
            dictionary.GetValueOrDefault<string, string, object>("missing").Should().BeNull();
            dictionary.GetValueOrDefault<int?, string, object>("k").Should().Be(1);
        }

        [Fact]
        public void ReplacementValidator_tolerates_null_and_rejects_non_documents()
        {
            Record.Exception(() => ReplacementValidator.EnsureIsValidReplacement(null, "r")).Should().BeNull();
            Record.Exception(() => ReplacementValidator.EnsureIsValidReplacement(new BsonArray(), "r")).Should().BeOfType<ArgumentException>();
        }

        [Fact]
        public void WireVersion_returns_null_for_an_unknown_wire_version()
        {
            WireVersion.ToServerVersion(1000).Should().BeNull();
            WireVersion.GetServerVersionForErrorMessage(1000).Should().Be("Unknown (wire version 1000)");
            WireVersion.ToServerVersion(WireVersion.Server60).Should().Be(new SemanticVersion(6, 0, 0));
        }

        [Fact]
        public void ExceptionMapper_returns_null_when_nothing_maps_and_accepts_a_null_command()
        {
            var connectionId = new ConnectionId(new ServerId(new ClusterId(0), new DnsEndPoint("localhost", 27017)), 0);

            ExceptionMapper.Map(connectionId, (BsonDocument)null).Should().BeNull();
            ExceptionMapper.Map(connectionId, (WriteConcernResult)null).Should().BeNull();
            ExceptionMapper.Map(connectionId, new BsonDocument("ok", 1)).Should().BeNull();
            ExceptionMapper.MapNotPrimaryOrNodeIsRecovering(connectionId, null, new BsonDocument("ok", 1), "errmsg").Should().BeNull();

            var exception = ExceptionMapper.MapNotPrimaryOrNodeIsRecovering(connectionId, null, new BsonDocument("code", 10107), "errmsg");
            exception.Should().BeOfType<MongoNotPrimaryException>();
            ((MongoNotPrimaryException)exception).Command.Should().BeNull();
        }

        [Fact]
        public void Providers_return_null_for_an_unset_variable_and_File_Exists_tolerates_null()
        {
            EnvironmentVariableProvider.Instance.GetEnvironmentVariable("NRT_" + Guid.NewGuid().ToString("N")).Should().BeNull();

            var file = FileSystemProvider.Instance.File;
            file.Exists(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).Should().BeFalse();
            file.Exists(null).Should().BeFalse();
            new FileWrapper().Exists(null).Should().BeFalse();
        }

        [Fact]
        public async Task FileWrapper_ReadAllText_and_ReadAllTextAsync_throw_for_a_null_path()
        {
            var subject = new FileWrapper();

            Record.Exception(() => subject.ReadAllText(null)).Should().BeOfType<ArgumentNullException>();
            (await Record.ExceptionAsync(() => subject.ReadAllTextAsync(null))).Should().BeOfType<ArgumentNullException>();
        }

        [Fact]
        public void SrvRecord_and_TxtRecord_guard_their_arguments()
        {
            Record.Exception(() => new TxtRecord(null)).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => new SrvRecord(null, TimeSpan.Zero)).Should().BeOfType<ArgumentNullException>();
            new TxtRecord(new List<string> { "a" }).Strings.Should().Equal("a");
        }

        // ---- Task 3: secrets, certificates, streams, Compression and Support ----

        // every type declared in the 12 Task 3 files (CompressorSource.cs also declares ICompressorSource; the static local
        // functions X509CertificateUtility.CopyIfNotCertificate2 and StreamExtensionMethods.DisposeStreamCallback compile to
        // "<...>g__..." methods, which the sweep skips, so they are pinned separately)
        private static readonly Type[] __task3Types =
        {
            typeof(SecureStringHelper), typeof(DecryptedSecureString), typeof(X509CertificateUtility), typeof(StreamExtensionMethods),
            typeof(ICompressor), typeof(NoopCompressor), typeof(SnappyCompressor), typeof(ZlibCompressor), typeof(ZstandardCompressor),
            typeof(CompressorTypeMapper), typeof(ICompressorSource), typeof(CompressorSource), typeof(EndPointExtensions)
        };

        // the nullable reference positions the sweep can see: Q4 ToInsecureString returns "" for a null secure string and the
        // certificate helpers return 0/ReferenceEquals/false for null; the decrypted buffers are null until first use
        private static readonly string[] __task3Nullable =
        {
            "SecureStringHelper.ToInsecureString(secureString)", "DecryptedSecureString._chars", "DecryptedSecureString._utf8Bytes",
            "X509CertificateUtility.GetCertificateHashCode(certificate)", "X509CertificateUtility.AreCertificatesEqual(lhs)",
            "X509CertificateUtility.AreCertificatesEqual(rhs)"
        };

        [Fact]
        public void Task3_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task3Types, __task3Nullable, failures);

            failures.Should().BeEmpty();
            __task3Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task3Nullable.Contains(key)).Should().HaveCount(__task3Nullable.Length);
#if NET10_0_OR_GREATER
            const int zlibCompressor = 9; // + the ZLibCompressionOptions field (net10.0+; a CompressionLevel enum field before)
#else
            const int zlibCompressor = 8;
#endif
            visited.Should().HaveCount(78 + zlibCompressor); // every reference position of the 13 types (independent of the annotations), counted by hand:
            // SecureStringHelper 4, DecryptedSecureString 6, X509CertificateUtility 9, StreamExtensionMethods 27, ICompressor 4,
            // NoopCompressor 4, SnappyCompressor 4, ZlibCompressor 8 or 9, ZstandardCompressor 4, CompressorTypeMapper 2,
            // ICompressorSource 1, CompressorSource 7, EndPointExtensions 6
        }

        [Fact]
        public void Task3_pins()
        {
            // Q4: null in, defined value out
            var toInsecureString = Methods(typeof(SecureStringHelper), "ToInsecureString").Single();
            AssertParameters(toInsecureString, "secureString");
            Return(toInsecureString).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(SecureStringHelper), "ToSecureString").Single()); // dereferenced
            AssertParameters(Methods(typeof(X509CertificateUtility), "GetCertificateHashCode").Single(), "certificate");
            AssertParameters(Methods(typeof(X509CertificateUtility), "AreCertificatesEqual").Single(), "lhs", "rhs");
            AssertParameters(Methods(typeof(X509CertificateUtility), "ArePrivateKeysEqual").Single()); // called after the null checks

            // the private local function returns the copy to dispose, or null when the input already was an X509Certificate2
            var copyIfNotCertificate2 = typeof(X509CertificateUtility).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
                .Single(m => m.Name.Contains("CopyIfNotCertificate2"));
            Return(copyIfNotCertificate2).ReadState.Should().Be(NullabilityState.Nullable);
            Param(copyIfNotCertificate2, "certificate").ReadState.Should().Be(NullabilityState.NotNull);
            Param(copyIfNotCertificate2, "certificate2").ReadState.Should().Be(NullabilityState.NotNull); // assigned on both paths

            // DecryptedSecureString: guarded constructor, buffers null until first use, results non-null
            AssertParameters(typeof(DecryptedSecureString).GetConstructors().Single());
            Field(typeof(DecryptedSecureString), "_chars").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(DecryptedSecureString), "_utf8Bytes").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(DecryptedSecureString), "_secureString").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(DecryptedSecureString), "GetChars").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(DecryptedSecureString), "GetUtf8Bytes").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // StreamExtensionMethods: every stream/buffer guarded or dereferenced; the sync/async twins are annotated identically
            var streamMethods = typeof(StreamExtensionMethods).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            streamMethods.Should().HaveCount(9);
            foreach (var method in streamMethods)
            {
                AssertParameters(method);
                if (method.ReturnType == typeof(Task))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull);
                }
            }

            // the timer/cancellation callback takes object? (TimerCallback and CancellationToken.Register(Action<object?>, object?))
            var disposeStreamCallback = typeof(StreamExtensionMethods).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
                .Single(m => m.Name.Contains("DisposeStreamCallback"));
            Param(disposeStreamCallback, "state").ReadState.Should().Be(NullabilityState.Nullable);

            // Compression
            Return(Methods(typeof(CompressorTypeMapper), "ToServerName").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            var tryFromServerName = Methods(typeof(CompressorTypeMapper), "TryFromServerName").Single();
            AssertParameters(tryFromServerName); // dereferenced
            tryFromServerName.GetParameters().SelectMany(FlowAttributes).Should().BeEmpty(); // the out is a value type
            AssertParameters(typeof(CompressorSource).GetConstructors().Single());
            Return(Methods(typeof(ICompressorSource), "Get").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var type in new[] { typeof(ICompressor), typeof(NoopCompressor), typeof(SnappyCompressor), typeof(ZlibCompressor), typeof(ZstandardCompressor) })
            {
                AssertParameters(Methods(type, "Compress").Single());
                AssertParameters(Methods(type, "Decompress").Single());
            }

            // Support
            foreach (var method in typeof(EndPointExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                AssertParameters(method);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            }
            GenericArgumentStates(Return(Methods(typeof(EndPointExtensions), "ToMongoServerAddresses").Single())).Should().Equal(NullabilityState.NotNull);
        }

        [Fact]
        public void Task3_interface_parity()
        {
            AssertInterfaceParity(typeof(NoopCompressor), typeof(ICompressor));
            AssertInterfaceParity(typeof(SnappyCompressor), typeof(ICompressor));
            AssertInterfaceParity(typeof(ZlibCompressor), typeof(ICompressor));
            AssertInterfaceParity(typeof(ZstandardCompressor), typeof(ICompressor));
            AssertInterfaceParity(typeof(CompressorSource), typeof(ICompressorSource));
        }

        [Fact]
        public void SecureStringHelper_and_DecryptedSecureString_handle_null_as_documented()
        {
            SecureStringHelper.ToInsecureString(null).Should().Be("");
            Record.Exception(() => new DecryptedSecureString(null)).Should().BeOfType<ArgumentNullException>();

            using var secureString = SecureStringHelper.ToSecureString("abc");
            SecureStringHelper.ToInsecureString(secureString).Should().Be("abc");
            using var decrypted = new DecryptedSecureString(secureString);
            decrypted.GetChars().Should().Equal('a', 'b', 'c');
            decrypted.GetUtf8Bytes().Should().Equal((byte)'a', (byte)'b', (byte)'c');
        }

        [Fact]
        public void X509CertificateUtility_handles_null_certificates()
        {
            X509CertificateUtility.AreCertificatesEqual(null, null).Should().BeTrue();
            X509CertificateUtility.GetCertificateHashCode(null).Should().Be(0);

            using var key = ECDsa.Create();
            var request = new CertificateRequest("CN=nrt-contract-test", key, HashAlgorithmName.SHA256);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            X509CertificateUtility.AreCertificatesEqual(null, certificate).Should().BeFalse();
            X509CertificateUtility.AreCertificatesEqual(certificate, null).Should().BeFalse();
            X509CertificateUtility.AreCertificatesEqual(certificate, certificate).Should().BeTrue();
            X509CertificateUtility.GetCertificateHashCode(certificate).Should().NotBe(0);
        }

        [Fact]
        public void Compression_mapper_source_and_zlib_behave_as_documented()
        {
            CompressorTypeMapper.TryFromServerName("bogus", out _).Should().BeFalse();
            CompressorTypeMapper.TryFromServerName("ZLIB", out var compressorType).Should().BeTrue();
            compressorType.Should().Be(CompressorType.Zlib);
            Record.Exception(() => CompressorTypeMapper.ToServerName((CompressorType)99)).Should().BeOfType<ArgumentOutOfRangeException>();

            var source = new CompressorSource(new[] { new CompressorConfiguration(CompressorType.Zlib) });
            Record.Exception(() => source.Get(CompressorType.Snappy)).Should().BeOfType<NotSupportedException>();
            source.Get(CompressorType.Zlib).Should().BeOfType<ZlibCompressor>();

            var bytes = Encoding.UTF8.GetBytes(new string('x', 1000));
            var compressor = new ZlibCompressor(null);
            using var compressed = new MemoryStream();
            compressor.Compress(new MemoryStream(bytes), compressed);
            compressed.Position = 0;
            using var decompressed = new MemoryStream();
            compressor.Decompress(compressed, decompressed);
            decompressed.ToArray().Should().Equal(bytes);
        }

        [Fact]
        public void EndPointExtensions_and_StreamExtensionMethods_behave_as_documented()
        {
            var address = new DnsEndPoint("h", 1).ToMongoServerAddress();
            address.Host.Should().Be("h");
            address.Port.Should().Be(1);
            Record.Exception(() => new UnsupportedEndPoint().ToMongoServerAddress()).Should().BeOfType<NotSupportedException>();

            Record.Exception(() => StreamExtensionMethods.ReadBytes(null, new byte[1], 0, 1)).Should().BeOfType<ArgumentNullException>();
        }

        // ---- Task 4: root internals ----

        // every type declared in the 5 Task 4 files (ClientSideProjectionSnippetsDeserializer.cs declares the static factory
        // and the generic deserializer)
        private static readonly Type[] __task4Types =
        {
            typeof(OperationContext), typeof(OperationContextExtensions), typeof(TargetFramework), typeof(AsyncCursorHelper),
            typeof(ClientSideProjectionSnippetsDeserializer), typeof(ClientSideProjectionSnippetsDeserializer<>)
        };

        // the nullable reference positions the sweep can see (the unconstrained Task<T?> results are pinned through
        // NullableFlag): Q5 the OpenTelemetry metadata is null unless the context was created with it, and the operation and
        // collection names of ForkWithOperationMetadata may be null (Pass 2e E2: IReadOperation/IWriteOperation.OperationName
        // is string?); the two cancellation token sources are created on first use
        private static readonly string[] __task4Nullable =
        {
            "OperationContext.OperationName", "OperationContext.DatabaseName", "OperationContext.CollectionName",
            "OperationContext.ForkWithOperationMetadata(operationName)", "OperationContext.ForkWithOperationMetadata(collectionName)",
            "OperationContext._remainingTimeoutCancellationTokenSource", "OperationContext._combinedCancellationTokenSource"
        };

        // the snippets are IBsonSerializer.Deserialize results (object?), so the array elements and the projector's
        // parameter elements are nullable
        private static readonly string[] __task4NullableNested =
        {
            "ClientSideProjectionSnippetsDeserializer`1._projector nested Object is Nullable",
            "ClientSideProjectionSnippetsDeserializer`1..ctor(projector) nested Object is Nullable",
            "ClientSideProjectionSnippetsDeserializer`1.DeserializeSnippets() nested Object is Nullable"
        };

        [Fact]
        public void Task4_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task4Types, __task4Nullable, failures);

            failures.Should().BeEquivalentTo(__task4NullableNested);
            __task4Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task4Nullable.Contains(key)).Should().HaveCount(__task4Nullable.Length);
            visited.Should().HaveCount(46); // every reference position of the 6 types (independent of the annotations), counted by hand:
            // OperationContext 22 (6 properties, 2 fields, 5 constructor parameters, Fork 1, ForkWithOperationMetadata 4, WaitTask 1,
            // WaitTaskAsync 2, WithTimeout 1), OperationContextExtensions 2, TargetFramework 1, AsyncCursorHelper 10,
            // ClientSideProjectionSnippetsDeserializer 4, ClientSideProjectionSnippetsDeserializer<TProjection> 7
        }

        [Fact]
        public void Task4_pins()
        {
            // OperationContext: guarded constructors, non-null forks and session/root, Q5 metadata
            foreach (var constructor in typeof(OperationContext).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                AssertParameters(constructor);
            }
            Property(typeof(OperationContext), "RootContext").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(OperationContext), "Session").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(OperationContext), "OperationName").WriteState.Should().Be(NullabilityState.Nullable);
            Property(typeof(OperationContext), "DatabaseName").WriteState.Should().Be(NullabilityState.Nullable);
            Property(typeof(OperationContext), "CollectionName").WriteState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(typeof(OperationContext), "ForkWithOperationMetadata").Single(), "operationName", "collectionName");
            foreach (var name in new[] { "Fork", "ForkWithOperationMetadata", "WithTimeout", "WaitTaskAsync" })
            {
                Return(Methods(typeof(OperationContext), name).Single()).ReadState.Should().Be(NullabilityState.NotNull);
            }
            AssertParameters(Methods(typeof(OperationContext), "WaitTask").Single());
            AssertParameters(Methods(typeof(OperationContext), "WaitTaskAsync").Single());
            Field(typeof(OperationContext), "_remainingTimeoutCancellationTokenSource").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(OperationContext), "_combinedCancellationTokenSource").ReadState.Should().Be(NullabilityState.Nullable);

            // OperationContextExtensions: the receiver is guarded
            AssertParameters(Methods(typeof(OperationContextExtensions), "IsRootContextTimeoutConfigured").Single());
            AssertParameters(Methods(typeof(OperationContextExtensions), "RemainingTimeoutOrDefault").Single());

            Property(typeof(TargetFramework), "Moniker").ReadState.Should().Be(NullabilityState.NotNull);

            // AsyncCursorHelper: the *OrDefault results are Task<T?> (the 1e rule), the others Task<T>/Task<bool> (raw flag at
            // position 1: unconstrained T)
            foreach (var name in new[] { "AnyAsync", "FirstAsync", "FirstOrDefaultAsync", "SingleAsync", "SingleOrDefaultAsync" })
            {
                var method = Methods(typeof(AsyncCursorHelper), name).Single();
                AssertParameters(method);
                Param(method, "cursorTask").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull); // IAsyncCursor<T> (the bare T is not asserted)
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
                if (name != "AnyAsync")
                {
                    NullableFlag(method.ReturnParameter, 1).Should().Be(name.EndsWith("OrDefaultAsync") ? (byte)2 : (byte)1, $"{name} result element");
                }
            }

            // ClientSideProjectionSnippetsDeserializer: non-null in and out; the projector takes object?[]
            var create = Methods(typeof(ClientSideProjectionSnippetsDeserializer), "Create").Single();
            AssertParameters(create);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            Param(create, "snippetDeserializers").ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            var constructor4 = typeof(ClientSideProjectionSnippetsDeserializer<>).GetConstructors().Single();
            AssertParameters(constructor4);
            Param(constructor4, "snippetDeserializers").ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Param(constructor4, "projector").GenericTypeArguments[0].ElementType.ReadState.Should().Be(NullabilityState.Nullable);
            NullableFlag(Methods(typeof(ClientSideProjectionSnippetsDeserializer<>), "Deserialize").Single().ReturnParameter, 0).Should().Be(1, "Deserialize returns a bare TProjection");
        }

        [Fact]
        public void Task4_interface_parity()
        {
            // IClientSideProjectionDeserializer is an empty marker interface (no member to compare); the snippets deserializer
            // implements it, as ClientSideProjectionHelper's "is IClientSideProjectionDeserializer" tests require
            typeof(IClientSideProjectionDeserializer).GetMembers().Should().BeEmpty();
            typeof(IClientSideProjectionDeserializer).IsAssignableFrom(typeof(ClientSideProjectionSnippetsDeserializer<int>)).Should().BeTrue();
        }

        [Fact]
        public void OperationContext_metadata_is_null_unless_set_and_forks_keep_the_root()
        {
            using var context = new OperationContext(NoCoreSession.NewHandle());
            context.OperationName.Should().BeNull();
            context.DatabaseName.Should().BeNull();
            context.CollectionName.Should().BeNull();
            context.IsTracingEnabled.Should().BeFalse();
            context.RootContext.Should().BeSameAs(context);
            context.Timeout.HasValue.Should().BeFalse();
            context.IsRootContextTimeoutConfigured().Should().BeFalse();
            context.RemainingTimeoutOrDefault(TimeSpan.FromSeconds(7)).Should().Be(TimeSpan.FromSeconds(7));

            using var forked = context.ForkWithOperationMetadata("op", "db", null, true);
            forked.RootContext.Should().BeSameAs(context);
            forked.OperationName.Should().Be("op");
            forked.DatabaseName.Should().Be("db");
            forked.CollectionName.Should().BeNull();
            forked.IsTracingEnabled.Should().BeTrue();

            using var withTimeout = forked.WithTimeout(TimeSpan.FromSeconds(1));
            withTimeout.RootContext.Should().BeSameAs(context);
            withTimeout.OperationName.Should().Be("op");
            withTimeout.DatabaseName.Should().Be("db");
            withTimeout.CollectionName.Should().BeNull();
            withTimeout.IsTracingEnabled.Should().BeTrue();
            withTimeout.Timeout.Should().Be(TimeSpan.FromSeconds(1));

            context.Fork().RootContext.Should().BeSameAs(context);

            // the token sources are created only when CombinedCancellationToken is read; Dispose tolerates their absence
            var unused = new OperationContext(NoCoreSession.NewHandle(), TimeSpan.FromSeconds(1));
            Record.Exception(() => unused.Dispose()).Should().BeNull();
        }

        [Fact]
        public async Task AsyncCursorHelper_OrDefault_methods_return_null_for_an_empty_cursor()
        {
            (await AsyncCursorHelper.FirstOrDefaultAsync(Task.FromResult<IAsyncCursor<string>>(new EmptyCursor<string>()), default)).Should().BeNull();
            (await AsyncCursorHelper.SingleOrDefaultAsync(Task.FromResult<IAsyncCursor<string>>(new EmptyCursor<string>()), default)).Should().BeNull();
        }

        [Fact]
        public void ClientSideProjectionSnippetsDeserializer_Create_binds_the_projector_by_reflection()
        {
            var serializer = ClientSideProjectionSnippetsDeserializer.Create(
                typeof(int),
                new IBsonSerializer[] { Int32Serializer.Instance },
                (Func<object[], int>)(a => (int)a[0]));
            serializer.Should().BeOfType<ClientSideProjectionSnippetsDeserializer<int>>();

            using (var reader = new BsonDocumentReader(new BsonDocument("_snippets", new BsonArray { 5 })))
            {
                serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader)).Should().Be(5);
            }

            using (var reader = new BsonDocumentReader(new BsonDocument("_snippets", new BsonArray { 5, 6 })))
            {
                Record.Exception(() => serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader))).Should().BeOfType<BsonSerializationException>();
            }

            // a null snippet reaches the projector as a null element
            var nullable = ClientSideProjectionSnippetsDeserializer.Create(
                typeof(string),
                new IBsonSerializer[] { new StringSerializer() },
                (Func<object[], string>)(a => a[0] == null ? "null" : (string)a[0]));
            using (var reader = new BsonDocumentReader(new BsonDocument("_snippets", new BsonArray { BsonNull.Value })))
            {
                nullable.Deserialize(BsonDeserializationContext.CreateRoot(reader)).Should().Be("null");
            }
        }

        [Fact]
        public void TargetFramework_Moniker_starts_with_net()
        {
            TargetFramework.Moniker.Should().StartWith("net");
        }

        private sealed class EmptyCursor<T> : IAsyncCursor<T>
        {
            public IEnumerable<T> Current => throw new InvalidOperationException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => default;
            public bool MoveNext(CancellationToken cancellationToken = default) => false;
            public Task<bool> MoveNextAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        }

        private sealed class UnsupportedEndPoint : EndPoint
        {
        }
    }
}
#endif
