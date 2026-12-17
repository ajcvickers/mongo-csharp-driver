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
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Bson.TestHelpers;
using MongoDB.Driver.Authentication;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Configuration;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Clusters.ServerSelectors;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
using Xunit;
// System.Net declares SrvRecord and TxtRecord too (net11.0)
using SrvRecord = MongoDB.Driver.Core.Misc.SrvRecord;
using TxtRecord = MongoDB.Driver.Core.Misc.TxtRecord;

namespace MongoDB.Driver.Core.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver infrastructure types (Core/Misc, Core/Configuration,
    // Core/Events, ...): annotations that encode a deliberate decision must be visible to consumers through reflection.
    // These tests never connect to a server.
    public class NullableInfrastructureContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static, parameterTypes);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        private static MethodInfo GenericMethod(Type type, string name)
        {
            var method = type.GetMethods(BindingFlags.Public | BindingFlags.Static).SingleOrDefault(m => m.Name == name && m.IsGenericMethodDefinition);
            method.Should().NotBeNull($"{type.Name}.{name}<T> should exist");
            return method;
        }

        private static ConstructorInfo Constructor(Type type, params Type[] parameterTypes)
        {
            var ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, parameterTypes);
            ctor.Should().NotBeNull($"{type.Name} constructor should exist");
            return ctor;
        }

        private static T Attribute<T>(ParameterInfo parameter) where T : System.Attribute
        {
            var attribute = parameter.GetCustomAttribute<T>();
            attribute.Should().NotBeNull($"{parameter.Member.Name}.{parameter.Name} should have {typeof(T).Name}");
            return attribute;
        }

        // the nullability the compiler recorded for a generic parameter's 'class'/'class?' constraint (1 = class, 2 = class?):
        // a NullableAttribute on the generic parameter, else the NullableContextAttribute of the declaring method or type
        private static byte ConstraintNullability(Type genericParameter)
        {
            static CustomAttributeData Find(IEnumerable<CustomAttributeData> attributes, string name) =>
                attributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices." + name);

            var attribute =
                Find(genericParameter.CustomAttributes, "NullableAttribute") ??
                (genericParameter.DeclaringMethod == null ? null : Find(genericParameter.DeclaringMethod.CustomAttributes, "NullableContextAttribute")) ??
                Find(genericParameter.DeclaringType.CustomAttributes, "NullableContextAttribute");
            attribute.Should().NotBeNull($"{genericParameter.Name} should carry nullable metadata for its constraint");
            return (byte)attribute.ConstructorArguments[0].Value;
        }

        private static void AssertParamNameIsNonNull(MethodBase method)
        {
            var parameter = method.GetParameters().Single(p => p.Name == "paramName");
            __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name}.paramName");
        }

        // ---- Ensure: null guards ----

        [Fact]
        public void Ensure_IsNotNull_should_promise_a_non_null_argument_and_return()
        {
            var method = GenericMethod(typeof(Ensure), nameof(Ensure.IsNotNull));
            var parameter = method.GetParameters()[0];
            Attribute<NotNullAttribute>(parameter);
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(method, 0).ReadState.Should().Be(NullabilityState.NotNull);
            method.ReturnParameter.GetCustomAttribute<NotNullAttribute>().Should().NotBeNull();
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            var typeParameter = method.GetGenericArguments()[0];
            typeParameter.GenericParameterAttributes.Should().HaveFlag(GenericParameterAttributes.ReferenceTypeConstraint);
            ConstraintNullability(typeParameter).Should().Be(2, "the constraint is 'class?' so nullable and class?-constrained type arguments do not warn CS8634");
            AssertParamNameIsNonNull(method);

            // behavior
            var value = new object();
            Ensure.IsNotNull(value, "x").Should().BeSameAs(value);
            Assert.Throws<ArgumentNullException>(() => Ensure.IsNotNull((string)null, "x")).ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_IsNotNullAndDoesNotContainAnyNulls_should_accept_nullable_items_and_return_non_null_items()
        {
            var method = GenericMethod(typeof(Ensure), nameof(Ensure.IsNotNullAndDoesNotContainAnyNulls));
            var values = Param(method, 0);
            values.WriteState.Should().Be(NullabilityState.Nullable);
            values.ReadState.Should().Be(NullabilityState.NotNull);
            values.GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullAttribute>(method.GetParameters()[0]);
            var result = Return(method);
            result.ReadState.Should().Be(NullabilityState.NotNull);
            result.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            ConstraintNullability(method.GetGenericArguments()[0]).Should().Be(1);
            AssertParamNameIsNonNull(method);

            // behavior
            var list = new[] { "a", "b" };
            Ensure.IsNotNullAndDoesNotContainAnyNulls(list, "x").Should().BeSameAs(list);
            Assert.Throws<ArgumentNullException>(() => Ensure.IsNotNullAndDoesNotContainAnyNulls((string[])null, "x")).ParamName.Should().Be("x");
            Assert.Throws<ArgumentNullException>(() => Ensure.IsNotNullAndDoesNotContainAnyNulls(new[] { "a", null }, "x")).ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_IsNotNullOrEmpty_string_should_promise_a_non_null_argument_and_return()
        {
            var method = Method(typeof(Ensure), nameof(Ensure.IsNotNullOrEmpty), typeof(string), typeof(string));
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(method, 0).ReadState.Should().Be(NullabilityState.NotNull);
            Attribute<NotNullAttribute>(method.GetParameters()[0]);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParamNameIsNonNull(method);

            // behavior
            Ensure.IsNotNullOrEmpty("a", "x").Should().Be("a");
            Assert.Throws<ArgumentNullException>(() => Ensure.IsNotNullOrEmpty((string)null, "x")).ParamName.Should().Be("x");
            var exception = Assert.Throws<ArgumentException>(() => Ensure.IsNotNullOrEmpty("", "x"));
            exception.GetType().Should().Be(typeof(ArgumentException));
            exception.ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_IsNotNullOrEmpty_enumerable_should_promise_a_non_null_argument_and_return()
        {
            var method = GenericMethod(typeof(Ensure), nameof(Ensure.IsNotNullOrEmpty));
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(method, 0).ReadState.Should().Be(NullabilityState.NotNull);
            Attribute<NotNullAttribute>(method.GetParameters()[0]);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParamNameIsNonNull(method);

            // behavior: both the ICollection<T> and the lazy-enumerable paths
            var list = new List<int> { 1 };
            Ensure.IsNotNullOrEmpty(list, "x").Should().BeSameAs(list);
            var lazy = Enumerable.Range(1, 1).Select(i => i);
            Ensure.IsNotNullOrEmpty(lazy, "x").Should().BeSameAs(lazy);
            Assert.Throws<ArgumentNullException>(() => Ensure.IsNotNullOrEmpty((IEnumerable<int>)null, "x")).ParamName.Should().Be("x");
            Assert.Throws<ArgumentException>(() => Ensure.IsNotNullOrEmpty(new List<int>(), "x")).ParamName.Should().Be("x");
            Assert.Throws<ArgumentException>(() => Ensure.IsNotNullOrEmpty(Enumerable.Empty<int>().Select(i => i), "x")).ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_IsNull_should_take_and_return_nullable()
        {
            var method = GenericMethod(typeof(Ensure), nameof(Ensure.IsNull));
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
            ConstraintNullability(method.GetGenericArguments()[0]).Should().Be(2);
            AssertParamNameIsNonNull(method);

            // behavior: a non-null value throws ArgumentNullException ("Value must be null.")
            Ensure.IsNull((string)null, "x").Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => Ensure.IsNull("a", "x")).ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_IsNullOrNotEmpty_should_take_and_return_nullable_with_NotNullIfNotNull()
        {
            var method = Method(typeof(Ensure), nameof(Ensure.IsNullOrNotEmpty), typeof(string), typeof(string));
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
            method.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>().ParameterName.Should().Be("value");
            AssertParamNameIsNonNull(method);

            // behavior
            Ensure.IsNullOrNotEmpty(null, "x").Should().BeNull();
            Ensure.IsNullOrNotEmpty("a", "x").Should().Be("a");
            Assert.Throws<ArgumentException>(() => Ensure.IsNullOrNotEmpty("", "x")).ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_HasValue_should_promise_a_value_on_the_argument_and_return()
        {
            var method = GenericMethod(typeof(Ensure), nameof(Ensure.HasValue));
            Attribute<NotNullAttribute>(method.GetParameters()[0]);
            method.ReturnParameter.GetCustomAttribute<NotNullAttribute>().Should().NotBeNull();
            AssertParamNameIsNonNull(method);

            // behavior
            Ensure.HasValue((int?)1, "x").Should().Be(1);
            var exception = Assert.Throws<ArgumentException>(() => Ensure.HasValue((int?)null, "x"));
            exception.GetType().Should().Be(typeof(ArgumentException));
            exception.ParamName.Should().Be("x");
        }

        // ---- Ensure: assertions ----

        [Fact]
        public void Ensure_That_bool_overloads_should_not_return_if_the_assertion_is_false()
        {
            var withoutParamName = Method(typeof(Ensure), nameof(Ensure.That), typeof(bool), typeof(string));
            Attribute<DoesNotReturnIfAttribute>(withoutParamName.GetParameters()[0]).ParameterValue.Should().BeFalse();
            Param(withoutParamName, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var withParamName = Method(typeof(Ensure), nameof(Ensure.That), typeof(bool), typeof(string), typeof(string));
            Attribute<DoesNotReturnIfAttribute>(withParamName.GetParameters()[0]).ParameterValue.Should().BeFalse();
            Param(withParamName, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withParamName, 2).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            Ensure.That(true, "message");
            Ensure.That(true, "message", "x");
            var exception = Assert.Throws<ArgumentException>(() => Ensure.That(false, "message"));
            exception.Message.Should().Be("message");
            exception.ParamName.Should().BeNull();
            Assert.Throws<ArgumentException>(() => Ensure.That(false, "message", "x")).ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_That_generic_should_return_the_value()
        {
            var method = GenericMethod(typeof(Ensure), nameof(Ensure.That));
            Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 3).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            Ensure.That("a", v => v.Length == 1, "x", "message").Should().Be("a");
            var exception = Assert.Throws<ArgumentException>(() => Ensure.That("ab", v => v.Length == 1, "x", "message"));
            exception.ParamName.Should().Be("x");
            exception.Message.Should().StartWith("message");
        }

        [Fact]
        public void Ensure_comparison_helpers_should_return_the_value_or_throw_with_the_param_name()
        {
            foreach (var name in new[] { nameof(Ensure.IsBetween), nameof(Ensure.IsEqualTo), nameof(Ensure.IsGreaterThan), nameof(Ensure.IsGreaterThanOrEqualTo), nameof(Ensure.IsNullOrBetween) })
            {
                AssertParamNameIsNonNull(GenericMethod(typeof(Ensure), name));
            }
            // IsEqualTo dereferences value (value.Equals(comparand)) but keeps an unconstrained T: [DisallowNull] rather than a notnull constraint
            var isEqualTo = GenericMethod(typeof(Ensure), nameof(Ensure.IsEqualTo));
            Attribute<DisallowNullAttribute>(isEqualTo.GetParameters()[0]);
            isEqualTo.GetGenericArguments()[0].GenericParameterAttributes.Should().Be(GenericParameterAttributes.None);

            Ensure.IsBetween(1, 0, 2, "x").Should().Be(1);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsBetween(3, 0, 2, "x")).ParamName.Should().Be("x");
            Ensure.IsEqualTo("a", "a", "x").Should().Be("a");
            var notEqual = Assert.Throws<ArgumentException>(() => Ensure.IsEqualTo(1, 2, "x"));
            notEqual.GetType().Should().Be(typeof(ArgumentException));
            notEqual.ParamName.Should().Be("x");
            Assert.Throws<NullReferenceException>(() => Ensure.IsEqualTo((string)null, "a", "x")); // unguarded, unchanged
            Ensure.IsGreaterThan(2, 1, "x").Should().Be(2);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThan(1, 1, "x")).ParamName.Should().Be("x");
            Ensure.IsGreaterThanOrEqualTo(1, 1, "x").Should().Be(1);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanOrEqualTo(0, 1, "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrBetween((int?)null, 0, 2, "x").Should().NotHaveValue();
            Ensure.IsNullOrBetween((int?)1, 0, 2, "x").Should().Be(1);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrBetween((int?)3, 0, 2, "x")).ParamName.Should().Be("x");
        }

        [Fact]
        public void Ensure_numeric_and_timeout_helpers_should_return_the_value_or_throw_with_the_param_name()
        {
            foreach (var method in typeof(Ensure).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => !m.IsGenericMethodDefinition && m.GetParameters().Any(p => p.Name == "paramName")))
            {
                AssertParamNameIsNonNull(method);
            }

            var minusOne = TimeSpan.FromSeconds(-1);
            Ensure.IsGreaterThanOrEqualToZero(0, "x").Should().Be(0);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanOrEqualToZero(-1, "x")).ParamName.Should().Be("x");
            Ensure.IsGreaterThanOrEqualToZero(0L, "x").Should().Be(0L);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanOrEqualToZero(-1L, "x")).ParamName.Should().Be("x");
            Ensure.IsGreaterThanOrEqualToZero(TimeSpan.Zero, "x").Should().Be(TimeSpan.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanOrEqualToZero(minusOne, "x")).ParamName.Should().Be("x");
            Ensure.IsGreaterThanZero(1, "x").Should().Be(1);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanZero(0, "x")).ParamName.Should().Be("x");
            Ensure.IsGreaterThanZero(1L, "x").Should().Be(1L);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanZero(0L, "x")).ParamName.Should().Be("x");
            Ensure.IsGreaterThanZero(1.5, "x").Should().Be(1.5);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanZero(0.0, "x")).ParamName.Should().Be("x");
            Ensure.IsGreaterThanZero(TimeSpan.FromSeconds(1), "x").Should().Be(TimeSpan.FromSeconds(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsGreaterThanZero(TimeSpan.Zero, "x")).ParamName.Should().Be("x");
            Ensure.IsInfiniteOrGreaterThanOrEqualToZero(Timeout.InfiniteTimeSpan, "x").Should().Be(Timeout.InfiniteTimeSpan);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsInfiniteOrGreaterThanOrEqualToZero(TimeSpan.FromSeconds(-2), "x")).ParamName.Should().Be("x");
            Ensure.IsInfiniteOrGreaterThanZero(Timeout.InfiniteTimeSpan, "x").Should().Be(Timeout.InfiniteTimeSpan);
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsInfiniteOrGreaterThanZero(TimeSpan.Zero, "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrGreaterThanOrEqualToZero((int?)null, "x").Should().NotHaveValue();
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrGreaterThanOrEqualToZero((int?)-1, "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrGreaterThanOrEqualToZero((long?)null, "x").Should().NotHaveValue();
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrGreaterThanOrEqualToZero((long?)-1, "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrGreaterThanZero((int?)null, "x").Should().NotHaveValue();
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrGreaterThanZero((int?)0, "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrGreaterThanZero((long?)null, "x").Should().NotHaveValue();
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrGreaterThanZero((long?)0, "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrGreaterThanZero((TimeSpan?)null, "x").Should().NotHaveValue();
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrGreaterThanZero((TimeSpan?)TimeSpan.Zero, "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrInfiniteOrGreaterThanOrEqualToZero((TimeSpan?)null, "x").Should().NotHaveValue();
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrInfiniteOrGreaterThanOrEqualToZero((TimeSpan?)TimeSpan.FromSeconds(-2), "x")).ParamName.Should().Be("x");
            Ensure.IsNullOrValidTimeout((TimeSpan?)null, "x").Should().NotHaveValue();
            Ensure.IsValidTimeout(Timeout.InfiniteTimeSpan, "x").Should().Be(Timeout.InfiniteTimeSpan);
            // pre-existing (unchanged): IsValidTimeout passes its message and paramName to ArgumentOutOfRangeException(paramName, message) in swapped order
            var invalid = Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsValidTimeout(TimeSpan.FromSeconds(-2), "x"));
            invalid.ParamName.Should().StartWith("Invalid timeout:");
            Assert.Throws<ArgumentOutOfRangeException>(() => Ensure.IsNullOrValidTimeout((TimeSpan?)TimeSpan.FromSeconds(-2), "x"));
        }

        // ---- SemanticVersion ----

        [Fact]
        public void SemanticVersion_members_should_have_the_expected_nullability()
        {
            var type = typeof(SemanticVersion);
            var ctor = Constructor(type, typeof(int), typeof(int), typeof(int), typeof(string));
            Param(ctor, 3).WriteState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(SemanticVersion.CommitHash)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(SemanticVersion.PreRelease)).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(SemanticVersion.CompareTo), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(SemanticVersion.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(SemanticVersion.Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(SemanticVersion.ToString))).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "op_Equality", "op_Inequality", "op_GreaterThan", "op_GreaterThanOrEqual", "op_LessThan", "op_LessThanOrEqual" })
            {
                var op = Method(type, name, type, type);
                Param(op, 0).WriteState.Should().Be(NullabilityState.Nullable, name);
                Param(op, 1).WriteState.Should().Be(NullabilityState.Nullable, name);
            }

            // behavior
            var subject = new SemanticVersion(1, 2, 3);
            subject.PreRelease.Should().BeNull();
            subject.CommitHash.Should().BeNull();
            new SemanticVersion(1, 2, 3, null).PreRelease.Should().BeNull();
            var internalBuild = new SemanticVersion(1, 2, 3, "rc1-4-gabcdef");
            internalBuild.PreRelease.Should().Be("rc1");
            internalBuild.CommitHash.Should().Be("abcdef");
            subject.CompareTo(null).Should().Be(1);
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals((SemanticVersion)null).Should().BeFalse();
            new SemanticVersion(1, 2, 3, "rc1").CompareTo(new SemanticVersion(1, 2, 3, "rc2")).Should().BeNegative();
            new SemanticVersion(1, 2, 3, "beta").CompareTo(new SemanticVersion(1, 2, 3, "alpha")).Should().BePositive();
        }

        [Fact]
        public void SemanticVersion_operators_should_accept_null()
        {
            var a = new SemanticVersion(1, 0, 0);
            SemanticVersion none = null;
            (a == none).Should().BeFalse();
            (none == a).Should().BeFalse();
            (none == null).Should().BeTrue();
            (a != none).Should().BeTrue();
            (a > none).Should().BeTrue();
            (none > a).Should().BeFalse();
            (a >= none).Should().BeTrue();
            (none < a).Should().BeTrue();
            (a < none).Should().BeFalse();
            (none <= a).Should().BeTrue();
            SemanticVersion otherNone = null;
            (none >= otherNone).Should().BeTrue();
        }

        [Fact]
        public void SemanticVersion_Parse_and_TryParse_should_have_the_expected_shapes()
        {
            var type = typeof(SemanticVersion);
            var parse = Method(type, nameof(SemanticVersion.Parse), typeof(string));
            Param(parse, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(parse).ReadState.Should().Be(NullabilityState.NotNull);
            var tryParse = Method(type, nameof(SemanticVersion.TryParse), typeof(string), type.MakeByRefType());
            Param(tryParse, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryParse.GetParameters()[0]).ReturnValue.Should().BeTrue();
            Param(tryParse, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryParse.GetParameters()[1]).ReturnValue.Should().BeTrue();

            // behavior: Parse(null) is a FormatException (no guard; null is just an invalid string)
            SemanticVersion.Parse("4.4.0-rc0").Should().Be(new SemanticVersion(4, 4, 0, "rc0"));
            Assert.Throws<FormatException>(() => SemanticVersion.Parse(null));
            Assert.Throws<FormatException>(() => SemanticVersion.Parse("x"));
            SemanticVersion.TryParse(null, out var result).Should().BeFalse();
            result.Should().BeNull();
            SemanticVersion.TryParse("5.0", out result).Should().BeTrue();
            result.Should().Be(new SemanticVersion(5, 0, 0));
        }

        // ---- Feature ----

        [Fact]
        public void Feature_members_should_have_the_expected_nullability()
        {
            var type = typeof(Feature);
            var staticProperties = type.GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == type).ToList();
            staticProperties.Should().NotBeEmpty();
            foreach (var property in staticProperties)
            {
                __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, property.Name);
                property.GetValue(null).Should().NotBeNull(property.Name);
            }

            var ctor = Constructor(type, typeof(string), typeof(int), typeof(int?), typeof(string));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 3).WriteState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(Feature.Name)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(Feature.NotSupportedMessage)).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(Feature.ThrowIfNotSupported), typeof(IMongoClient), typeof(CancellationToken)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(Feature.ThrowIfNotSupportedAsync), typeof(IMongoClient), typeof(CancellationToken)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(Feature.ToString))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            var feature = new Feature("Test", 10, 12);
            feature.NotSupportedMessage.Should().BeNull();
            feature.IsSupported(9).Should().BeFalse();
            feature.IsSupported(10).Should().BeTrue();
            feature.IsSupported(12).Should().BeFalse();
            Assert.Throws<NotSupportedException>(() => feature.ThrowIfNotSupported(9)).Message.Should().Contain("does not support the Test feature");
            Assert.Throws<NotSupportedException>(() => new Feature("Test", 10, notSupportedMessage: "custom").ThrowIfNotSupported(9)).Message.Should().Be("custom");
            feature.ToString().Should().Be("Test feature added in 10 wire protocol and removed in 12 wire protocol.");
        }

        // ---- EndPointHelper ----

        private sealed class OtherEndPoint : EndPoint
        {
        }

        [Fact]
        public void EndPointHelper_members_should_have_the_expected_nullability()
        {
            var type = typeof(EndPointHelper);
            var comparer = Property(type, nameof(EndPointHelper.EndPointEqualityComparer));
            comparer.ReadState.Should().Be(NullabilityState.NotNull);
            // IEqualityComparer<EndPoint>: the BCL interface's Equals(T?, T?) accepts null and GetHashCode is [DisallowNull] (net6.0+)
            comparer.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            var contains = Method(type, nameof(EndPointHelper.Contains), typeof(IEnumerable<EndPoint>), typeof(EndPoint));
            Param(contains, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(contains, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var equals = Method(type, nameof(EndPointHelper.Equals), typeof(EndPoint), typeof(EndPoint));
            Param(equals, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(equals, 1).WriteState.Should().Be(NullabilityState.Nullable);
            var fromObjectData = Method(type, nameof(EndPointHelper.FromObjectData), typeof(List<object>));
            Param(fromObjectData, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(fromObjectData).ReadState.Should().Be(NullabilityState.Nullable);
            fromObjectData.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>().ParameterName.Should().Be("info");
            var getObjectData = Method(type, nameof(EndPointHelper.GetObjectData), typeof(EndPoint));
            Param(getObjectData, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(getObjectData).ReadState.Should().Be(NullabilityState.Nullable);
            var sequenceEquals = Method(type, nameof(EndPointHelper.SequenceEquals), typeof(IEnumerable<EndPoint>), typeof(IEnumerable<EndPoint>));
            Param(sequenceEquals, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(sequenceEquals, 1).WriteState.Should().Be(NullabilityState.Nullable);
            var parse = Method(type, nameof(EndPointHelper.Parse), typeof(string));
            Param(parse, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(parse).ReadState.Should().Be(NullabilityState.NotNull);
            var toString = Method(type, nameof(EndPointHelper.ToString), typeof(EndPoint));
            Param(toString, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(toString).ReadState.Should().Be(NullabilityState.NotNull);
            var tryParse = Method(type, nameof(EndPointHelper.TryParse), typeof(string), typeof(EndPoint).MakeByRefType());
            Param(tryParse, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryParse.GetParameters()[0]).ReturnValue.Should().BeTrue();
            Param(tryParse, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryParse.GetParameters()[1]).ReturnValue.Should().BeTrue();
            var getHostAndPort = Method(type, nameof(EndPointHelper.GetHostAndPort), typeof(EndPoint));
            Return(getHostAndPort).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void EndPointHelper_behavior_should_match_the_annotations()
        {
            var dns = new DnsEndPoint("localhost", 27017);
            var ip = new IPEndPoint(IPAddress.Loopback, 27017);
            EndPointHelper.EndPointEqualityComparer.Equals(null, null).Should().BeTrue();
            EndPointHelper.EndPointEqualityComparer.Equals(dns, null).Should().BeFalse();
            Assert.Throws<NullReferenceException>(() => EndPointHelper.EndPointEqualityComparer.GetHashCode(null)); // [DisallowNull] on the BCL interface, unchanged
            EndPointHelper.Equals(null, null).Should().BeTrue();
            EndPointHelper.Equals(dns, null).Should().BeFalse();
            EndPointHelper.Equals(dns, new DnsEndPoint("localhost", 27017)).Should().BeTrue();
            EndPointHelper.Contains(new EndPoint[] { dns }, null).Should().BeFalse(); // tolerated (unchanged) although the parameter is non-null
            EndPointHelper.Contains(new EndPoint[] { dns }, new DnsEndPoint("localhost", 27017)).Should().BeTrue();
            Assert.Throws<ArgumentNullException>(() => EndPointHelper.Contains(null, dns));
            EndPointHelper.SequenceEquals(null, null).Should().BeTrue();
            EndPointHelper.SequenceEquals(new EndPoint[] { dns }, null).Should().BeFalse();
            EndPointHelper.FromObjectData(null).Should().BeNull();
            EndPointHelper.FromObjectData(EndPointHelper.GetObjectData(dns)).Should().Be(dns);
            EndPointHelper.FromObjectData(EndPointHelper.GetObjectData(ip)).Should().Be(ip);
            EndPointHelper.GetObjectData(null).Should().BeNull();
            EndPointHelper.GetObjectData(new OtherEndPoint()).Should().BeNull();
            EndPointHelper.Parse("localhost:27018").Should().Be(new DnsEndPoint("localhost", 27018));
            Assert.Throws<ArgumentNullException>(() => EndPointHelper.Parse(null)).ParamName.Should().Be("value");
            Assert.Throws<ArgumentException>(() => EndPointHelper.Parse("a:b:c")).ParamName.Should().Be("value");
            EndPointHelper.TryParse(null, out var result).Should().BeFalse();
            result.Should().BeNull();
            EndPointHelper.TryParse("[::1]:27018", out result).Should().BeTrue();
            result.Should().Be(new IPEndPoint(IPAddress.IPv6Loopback, 27018));
            EndPointHelper.ToString(dns).Should().Be("localhost:27017");
            EndPointHelper.ToString(ip).Should().Be("127.0.0.1:27017");
            Assert.Throws<NullReferenceException>(() => EndPointHelper.ToString(null)); // unguarded, unchanged
            dns.GetHostAndPort().Should().Be(("localhost", 27017));
            new OtherEndPoint().GetHostAndPort().Should().Be(((string)null, 0));
        }

        // ---- Range<T> ----

        [Fact]
        public void Range_members_should_have_the_expected_nullability()
        {
            var type = typeof(Range<int>);
            Param(Method(type, nameof(Range<int>.Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(Range<int>.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(Range<int>.Overlaps), type), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(Range<int>.ToString))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentOutOfRangeException>(() => new Range<int>(2, 1)).ParamName.Should().Be("min");
            var subject = new Range<int>(1, 3);
            subject.Equals((Range<int>)null).Should().BeFalse();
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals(new Range<int>(1, 3)).Should().BeTrue();
            subject.Overlaps(new Range<int>(3, 4)).Should().BeTrue();
            Assert.Throws<NullReferenceException>(() => subject.Overlaps(null)); // unguarded, unchanged
            subject.ToString().Should().Be("[1, 3]");
        }

        // ---- BatchableSource<T> / IBatchableSource<T> ----

        [Fact]
        public void BatchableSource_members_should_be_non_null()
        {
            foreach (var type in new[] { typeof(BatchableSource<BsonDocument>), typeof(IBatchableSource<BsonDocument>) })
            {
                Property(type, nameof(IBatchableSource<BsonDocument>.Items)).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                foreach (var name in new[] { nameof(IBatchableSource<BsonDocument>.GetBatchItems), nameof(IBatchableSource<BsonDocument>.GetProcessedItems), nameof(IBatchableSource<BsonDocument>.GetUnprocessedItems) })
                {
                    Return(Method(type, name)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{name}");
                }
            }

            var concrete = typeof(BatchableSource<BsonDocument>);
            Param(Constructor(concrete, typeof(IReadOnlyList<BsonDocument>), typeof(bool)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(concrete, typeof(IReadOnlyList<BsonDocument>), typeof(int), typeof(int), typeof(bool)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => new BatchableSource<BsonDocument>(null)).ParamName.Should().Be("items");
            Assert.Throws<ArgumentNullException>(() => new BatchableSource<BsonDocument>(null, 0, 0, false)).ParamName.Should().Be("items");
            var subject = new BatchableSource<int>(new[] { 1, 2, 3 }, 1, 2, canBeSplit: true);
            subject.GetBatchItems().Should().Equal(2, 3);
            subject.SetProcessedCount(1);
            subject.GetProcessedItems().Should().Equal(2);
            subject.GetUnprocessedItems().Should().Equal(3);
        }

        // ---- batchable source serializers ----

        [Fact]
        public void FixedCountBatchableSourceSerializer_should_take_and_serialize_non_null()
        {
            var type = typeof(FixedCountBatchableSourceSerializer<BsonDocument>);
            var ctor = Constructor(type, typeof(IBsonSerializer<BsonDocument>), typeof(IElementNameValidator), typeof(int));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(SerializerBase<object>.Serialize), typeof(BsonSerializationContext), typeof(BsonSerializationArgs), typeof(BatchableSource<BsonDocument>)), 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior
            var validator = NoOpElementNameValidator.Instance;
            Assert.Throws<ArgumentNullException>(() => new FixedCountBatchableSourceSerializer<BsonDocument>(null, validator, 1)).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => new FixedCountBatchableSourceSerializer<BsonDocument>(BsonDocumentSerializer.Instance, null, 1)).ParamName.Should().Be("itemElementNameValidator");
            var subject = new FixedCountBatchableSourceSerializer<BsonDocument>(BsonDocumentSerializer.Instance, validator, 2);
            subject.Equals(null).Should().BeFalse();
            subject.Equals(new FixedCountBatchableSourceSerializer<BsonDocument>(BsonDocumentSerializer.Instance, validator, 2)).Should().BeTrue();
            using var stream = new MemoryStream();
            using var writer = new BsonBinaryWriter(stream);
            var context = BsonSerializationContext.CreateRoot(writer);
            Assert.Throws<ArgumentNullException>(() => subject.Serialize(context, default, null)).ParamName.Should().Be("value");
            var source = new BatchableSource<BsonDocument>(new[] { new BsonDocument("a", 1), new BsonDocument("b", 2), new BsonDocument("c", 3) });
            subject.Serialize(context, default, source);
            stream.Length.Should().Be(2 * new BsonDocument("a", 1).ToBson().Length);
        }

        [Fact]
        public void SizeLimitingBatchableSourceSerializer_should_take_and_serialize_non_null()
        {
            var type = typeof(SizeLimitingBatchableSourceSerializer<BsonDocument>);
            var ctor = Constructor(type, typeof(IBsonSerializer<BsonDocument>), typeof(IElementNameValidator), typeof(int), typeof(int), typeof(int));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(SerializerBase<object>.Serialize), typeof(BsonSerializationContext), typeof(BsonSerializationArgs), typeof(BatchableSource<BsonDocument>)), 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior
            var validator = NoOpElementNameValidator.Instance;
            Assert.Throws<ArgumentNullException>(() => new SizeLimitingBatchableSourceSerializer<BsonDocument>(null, validator, 1, 1, 1)).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => new SizeLimitingBatchableSourceSerializer<BsonDocument>(BsonDocumentSerializer.Instance, null, 1, 1, 1)).ParamName.Should().Be("itemElementNameValidator");
            var itemSize = new BsonDocument("a", 1).ToBson().Length;
            var subject = new SizeLimitingBatchableSourceSerializer<BsonDocument>(BsonDocumentSerializer.Instance, validator, 10, 1024, itemSize + 1);
            subject.Equals(null).Should().BeFalse();

            // a binary writer: the batch is split once the size limit is exceeded (the second item is removed again)
            using (var stream = new MemoryStream())
            using (var writer = new BsonBinaryWriter(stream))
            {
                var context = BsonSerializationContext.CreateRoot(writer);
                Assert.Throws<ArgumentNullException>(() => subject.Serialize(context, default, null)).ParamName.Should().Be("value");
                var source = new BatchableSource<BsonDocument>(new[] { new BsonDocument("a", 1), new BsonDocument("b", 2) }, canBeSplit: true);
                subject.Serialize(context, default, source);
                source.ProcessedCount.Should().Be(1);
                stream.Length.Should().Be(itemSize);
                var unsplittable = new BatchableSource<BsonDocument>(new[] { new BsonDocument("a", 1), new BsonDocument("b", 2) }, canBeSplit: false);
                Assert.Throws<ArgumentException>(() => subject.Serialize(context, default, unsplittable));
            }

            // a non-binary writer has no position, so the size limit is not applied
            var document = new BsonDocument();
            using (var documentWriter = new BsonDocumentWriter(document))
            {
                documentWriter.WriteStartDocument();
                documentWriter.WriteName("items");
                documentWriter.WriteStartArray();
                var source = new BatchableSource<BsonDocument>(new[] { new BsonDocument("a", 1), new BsonDocument("b", 2) }, canBeSplit: true);
                subject.Serialize(BsonSerializationContext.CreateRoot(documentWriter), default, source);
                documentWriter.WriteEndArray();
                documentWriter.WriteEndDocument();
                source.ProcessedCount.Should().Be(2);
            }
        }

        // ---- internal helpers (IndexMap x2, OperationCallbackState, TaskExtensions, SemaphoreSlimSignalable) ----

        [Fact]
        public void IndexMaps_should_be_non_null()
        {
            foreach (var type in new[] { typeof(MongoDB.Driver.Core.Misc.IndexMap), typeof(MongoDB.Driver.Support.IndexMap) })
            {
                Property(type, "IdentityMap").ReadState.Should().Be(NullabilityState.NotNull, type.FullName);
                Return(Method(type, "Add", typeof(int), typeof(int))).ReadState.Should().Be(NullabilityState.NotNull, type.FullName);
            }

            // behavior
            MongoDB.Driver.Core.Misc.IndexMap coreMap = new MongoDB.Driver.Core.Misc.IndexMap.RangeBased();
            coreMap = coreMap.Add(0, 5).Add(1, 6);
            coreMap.Should().BeOfType<MongoDB.Driver.Core.Misc.IndexMap.RangeBased>();
            coreMap = coreMap.Add(5, 0);
            coreMap.Should().BeOfType<MongoDB.Driver.Core.Misc.IndexMap.DictionaryBased>();
            coreMap.Map(1).Should().Be(6);
            Assert.Throws<KeyNotFoundException>(() => coreMap.Map(3));
            MongoDB.Driver.Support.IndexMap supportMap = new MongoDB.Driver.Support.IndexMap.RangeBased();
            supportMap = supportMap.Add(0, 5);
            supportMap.Map(0).Should().Be(5);
            Assert.Throws<KeyNotFoundException>(() => supportMap.Map(1));
            MongoDB.Driver.Support.IndexMap.IdentityMap.Map(7).Should().Be(7);
        }

        [Fact]
        public void OperationCallbackState_should_track_status()
        {
            var subject = new OperationCallbackState<string>("subject");
            subject.Subject.Should().Be("subject");
            subject.Status.Should().Be(OperationCallbackState<string>.OperationStatus.InProgress);
            subject.TryChangeStatusFromInProgress(OperationCallbackState<string>.OperationStatus.Done).Should().BeTrue();
            subject.TryChangeStatusFromInProgress(OperationCallbackState<string>.OperationStatus.Interrupted).Should().BeFalse();
            subject.Status.Should().Be(OperationCallbackState<string>.OperationStatus.Done);
        }

        [Fact]
        public void TaskExtensions_should_take_non_null_tasks()
        {
            var type = typeof(MongoDB.Driver.Core.Misc.TaskExtensions);
            Param(Method(type, nameof(MongoDB.Driver.Core.Misc.TaskExtensions.WaitTask), typeof(Task), typeof(TimeSpan), typeof(CancellationToken)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(MongoDB.Driver.Core.Misc.TaskExtensions.IgnoreExceptions), typeof(Task)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            Task.CompletedTask.WaitTask(TimeSpan.Zero, CancellationToken.None);
            Assert.Throws<InvalidOperationException>(() => Task.FromException(new InvalidOperationException()).WaitTask(TimeSpan.Zero, CancellationToken.None));
            var pending = new TaskCompletionSource<bool>();
            Assert.Throws<TimeoutException>(() => pending.Task.WaitTask(TimeSpan.FromMilliseconds(1), CancellationToken.None));
        }

        [Fact]
        public void SemaphoreSlimSignalable_should_expose_non_null_awaiters_and_signal()
        {
            var type = typeof(SemaphoreSlimSignalable);
            Return(Method(type, nameof(SemaphoreSlimSignalable.CreateAwaiter))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(SemaphoreSlimSignalable.SemaphoreSlimSignalableAwaiter), type), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: a signaled semaphore reports Signaled (the signaled cancellation context carries no token sources);
            // after Reset an empty semaphore times out (the linked token source is used)
            using var subject = new SemaphoreSlimSignalable(0);
            subject.Signal();
            subject.WaitSignaled(TimeSpan.FromMilliseconds(1), CancellationToken.None).Should().Be(SemaphoreSlimSignalable.SemaphoreWaitResult.Signaled);
            subject.WaitSignaledAsync(TimeSpan.FromMilliseconds(1), CancellationToken.None).GetAwaiter().GetResult().Should().Be(SemaphoreSlimSignalable.SemaphoreWaitResult.Signaled);
            subject.Reset();
            subject.WaitSignaled(TimeSpan.FromMilliseconds(1), CancellationToken.None).Should().Be(SemaphoreSlimSignalable.SemaphoreWaitResult.TimedOut);
            subject.WaitSignaledAsync(TimeSpan.FromMilliseconds(1), CancellationToken.None).GetAwaiter().GetResult().Should().Be(SemaphoreSlimSignalable.SemaphoreWaitResult.TimedOut);
            subject.Release();
            using (var awaiter = subject.CreateAwaiter())
            {
                awaiter.WaitSignaled(TimeSpan.FromMilliseconds(1), CancellationToken.None).Should().BeTrue();
            }
            subject.Count.Should().Be(1);
        }

        // ---- Core/Configuration settings classes ----

        private static ParameterInfo NamedParam(MethodBase method, string name)
        {
            var parameter = method.GetParameters().SingleOrDefault(p => p.Name == name);
            parameter.Should().NotBeNull($"{method.DeclaringType.Name}.{method.Name} should have a parameter named {name}");
            return parameter;
        }

        // the nullability of T in an Optional<T> parameter
        private static NullabilityInfo OptionalArg(MethodBase method, string name) =>
            __context.Create(NamedParam(method, name)).GenericTypeArguments[0];

        private static ConstructorInfo PublicConstructor(Type type) =>
            type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();

        private static ConstructorInfo InternalConstructor(Type type, int parameterCount) =>
            type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(c => c.IsAssembly && c.GetParameters().Length == parameterCount);

        // a With method taking the same parameter types as the given constructor
        private static MethodInfo MatchingWith(Type type, ConstructorInfo ctor, string name = "With") =>
            Method(type, name, ctor.GetParameters().Select(p => p.ParameterType).ToArray());

        private static void AssertOptionalArgs(MethodBase method, NullabilityState expected, params string[] names)
        {
            foreach (var name in names)
            {
                OptionalArg(method, name).WriteState.Should().Be(expected, $"{method.DeclaringType.Name}.{method.Name} {name}");
            }
        }

        private static void AssertProperties(Type type, NullabilityState expected, params string[] names)
        {
            foreach (var name in names)
            {
                Property(type, name).ReadState.Should().Be(expected, $"{type.Name}.{name}");
            }
        }

        private static void AssertEqualityMembersAcceptNull(Type type)
        {
            Param(Method(type, "op_Equality", type, type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "op_Equality", type, type), 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "op_Inequality", type, type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "op_Inequality", type, type), 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void ClusterSettings_members_should_have_the_expected_nullability()
        {
            var type = typeof(ClusterSettings);
            var ctor = PublicConstructor(type);
            var with = MatchingWith(type, ctor);
            foreach (var method in new MethodBase[] { ctor, with })
            {
                AssertOptionalArgs(method, NullabilityState.Nullable, "cryptClientSettings", "replicaSetName", "serverApi", "preServerSelector", "postServerSelector", "srvAllowedHostsSuffix");
                AssertOptionalArgs(method, NullabilityState.NotNull, "endPoints", "srvServiceName");
                OptionalArg(method, "endPoints").GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            }
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            AssertProperties(type, NullabilityState.Nullable, "CryptClientSettings", "ReplicaSetName", "ServerApi", "PreServerSelector", "PostServerSelector", "SrvAllowedHostsSuffix");
            AssertProperties(type, NullabilityState.NotNull, "EndPoints", "SrvServiceName");
            Property(type, "EndPoints").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void ClusterSettings_behavior_should_match_the_annotations()
        {
            var subject = new ClusterSettings();
            subject.CryptClientSettings.Should().BeNull();
            subject.ReplicaSetName.Should().BeNull();
            subject.ServerApi.Should().BeNull();
            subject.PreServerSelector.Should().BeNull();
            subject.PostServerSelector.Should().BeNull();
            subject.SrvAllowedHostsSuffix.Should().BeNull();
            subject.EndPoints.Should().Equal(new DnsEndPoint("localhost", 27017));
            subject.SrvServiceName.Should().Be("mongodb");
            subject.GetInitialClusterType().Should().Be(ClusterType.Unknown);

            var cryptClientSettings = new CryptClientSettings(null, null, null, null, null, null, null);
            var serverApi = new ServerApi(ServerApiVersion.V1);
            var preSelector = new DelegateServerSelector((c, s) => s);
            var postSelector = new DelegateServerSelector((c, s) => s);
            var endPoint = new DnsEndPoint("example.com", 27018);
            var changed = subject.With(
                cryptClientSettings: cryptClientSettings,
                endPoints: new[] { endPoint },
                replicaSetName: "rs",
                serverApi: serverApi,
                preServerSelector: preSelector,
                postServerSelector: postSelector,
                srvAllowedHostsSuffix: "example.com",
                srvServiceName: "custom");
            changed.CryptClientSettings.Should().BeSameAs(cryptClientSettings);
            changed.EndPoints.Should().Equal(endPoint);
            changed.ReplicaSetName.Should().Be("rs");
            changed.ServerApi.Should().BeSameAs(serverApi);
            changed.PreServerSelector.Should().BeSameAs(preSelector);
            changed.PostServerSelector.Should().BeSameAs(postSelector);
            changed.SrvAllowedHostsSuffix.Should().Be("example.com");
            changed.SrvServiceName.Should().Be("custom");
            changed.GetInitialClusterType().Should().Be(ClusterType.ReplicaSet);

            // an unset With argument keeps the current value
            var kept = changed.With(loadBalanced: false);
            kept.ReplicaSetName.Should().Be("rs");
            kept.PreServerSelector.Should().BeSameAs(preSelector);
            kept.PostServerSelector.Should().BeSameAs(postSelector);

            // null resets the unset-able options
            var reset = changed.With(
                cryptClientSettings: null,
                replicaSetName: null,
                serverApi: null,
                preServerSelector: Optional.Create<IServerSelector>(null),
                postServerSelector: Optional.Create<IServerSelector>(null),
                srvAllowedHostsSuffix: null);
            reset.CryptClientSettings.Should().BeNull();
            reset.ReplicaSetName.Should().BeNull();
            reset.ServerApi.Should().BeNull();
            reset.PreServerSelector.Should().BeNull();
            reset.PostServerSelector.Should().BeNull();
            reset.SrvAllowedHostsSuffix.Should().BeNull();
            reset.EndPoints.Should().Equal(endPoint);
            reset.GetInitialClusterType().Should().Be(ClusterType.Unknown);

            // the end points are guarded
            Assert.Throws<ArgumentNullException>(() => new ClusterSettings(endPoints: Optional.Enumerable<EndPoint>(null))).ParamName.Should().Be("endPoints");
            Assert.Throws<ArgumentNullException>(() => subject.With(endPoints: Optional.Enumerable<EndPoint>(null))).ParamName.Should().Be("endPoints");
        }

        [Fact]
        public void ConnectionSettings_members_should_have_the_expected_nullability()
        {
            var type = typeof(ConnectionSettings);
            var ctor = PublicConstructor(type);
            var with = MatchingWith(type, ctor);
            var internalCtor = InternalConstructor(type, 8);
            var withInternal = Method(type, "WithInternal", internalCtor.GetParameters().Select(p => p.Name == "authenticatorFactory" ? typeof(Optional<>).MakeGenericType(p.ParameterType) : p.ParameterType).ToArray());
            foreach (var method in new MethodBase[] { ctor, with, internalCtor, withInternal })
            {
                AssertOptionalArgs(method, NullabilityState.Nullable, "libraryInfo", "applicationName");
                AssertOptionalArgs(method, NullabilityState.NotNull, "compressors");
                OptionalArg(method, "compressors").GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            }
            Param(internalCtor, 0).WriteState.Should().Be(NullabilityState.Nullable); // authenticatorFactory
            AssertOptionalArgs(withInternal, NullabilityState.Nullable, "authenticatorFactory");
            AssertOptionalArgs(internalCtor, NullabilityState.NotNull, "connectionIdLocalValueProvider");
            AssertOptionalArgs(withInternal, NullabilityState.NotNull, "connectionIdLocalValueProvider");
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            Return(withInternal).ReadState.Should().Be(NullabilityState.NotNull);
            AssertProperties(type, NullabilityState.Nullable, "ApplicationName", "LibraryInfo", "AuthenticatorFactory");
            AssertProperties(type, NullabilityState.NotNull, "Compressors", "ConnectionIdLocalValueProvider");
        }

        [Fact]
        public void ConnectionSettings_behavior_should_match_the_annotations()
        {
            var subject = new ConnectionSettings();
            subject.ApplicationName.Should().BeNull();
            subject.LibraryInfo.Should().BeNull();
            subject.AuthenticatorFactory.Should().BeNull();
            subject.Compressors.Should().BeEmpty();
            subject.ConnectionIdLocalValueProvider.Should().NotBeNull();

            var libraryInfo = new LibraryInfo("lib", "1.0");
            var compressor = new CompressorConfiguration(CompressorType.Zlib);
            var changed = subject.With(applicationName: "app", libraryInfo: libraryInfo, compressors: new[] { compressor });
            changed.ApplicationName.Should().Be("app");
            changed.LibraryInfo.Should().BeSameAs(libraryInfo);
            changed.Compressors.Should().Equal(compressor);

            var authenticatorFactory = new AuthenticatorFactory(() => null);
            var withFactory = changed.WithInternal(authenticatorFactory: authenticatorFactory);
            withFactory.AuthenticatorFactory.Should().BeSameAs(authenticatorFactory);
            withFactory.With(maxIdleTime: TimeSpan.FromMinutes(1)).AuthenticatorFactory.Should().BeSameAs(authenticatorFactory); // With keeps it

            // null resets the unset-able options
            var reset = withFactory.With(applicationName: null, libraryInfo: null);
            reset.ApplicationName.Should().BeNull();
            reset.LibraryInfo.Should().BeNull();
            reset.Compressors.Should().Equal(compressor);
            withFactory.WithInternal(authenticatorFactory: Optional.Create<IAuthenticatorFactory>(null)).AuthenticatorFactory.Should().BeNull();

            // guards
            Assert.Throws<ArgumentNullException>(() => new ConnectionSettings(compressors: Optional.Enumerable<CompressorConfiguration>(null))).ParamName.Should().Be("compressors");
            Assert.Throws<ArgumentException>(() => new ConnectionSettings(applicationName: new string('a', 129))).ParamName.Should().Be("applicationName");
        }

        [Fact]
        public void ConnectionPoolSettings_and_ServerSettings_should_return_non_null_and_guard_their_values()
        {
            Return(MatchingWith(typeof(ConnectionPoolSettings), PublicConstructor(typeof(ConnectionPoolSettings)))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(MatchingWith(typeof(ServerSettings), PublicConstructor(typeof(ServerSettings)))).ReadState.Should().Be(NullabilityState.NotNull);

            var pool = new ConnectionPoolSettings();
            pool.MaxConnections.Should().Be(100);
            pool.MinConnections.Should().Be(0);
            pool.IsPausable.Should().BeTrue();
            pool.With(maxConnections: 5).MaxConnections.Should().Be(5);
            pool.WithInternal(isPausable: false).IsPausable.Should().BeFalse();
            Assert.Throws<ArgumentOutOfRangeException>(() => new ConnectionPoolSettings(maxConnections: 0)).ParamName.Should().Be("maxConnections");

            var server = new ServerSettings();
            server.HeartbeatInterval.Should().Be(TimeSpan.FromSeconds(10));
            server.HeartbeatTimeout.Should().Be(Timeout.InfiniteTimeSpan);
            server.With(heartbeatInterval: TimeSpan.FromSeconds(1)).HeartbeatInterval.Should().Be(TimeSpan.FromSeconds(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServerSettings(heartbeatInterval: TimeSpan.FromSeconds(-1))).ParamName.Should().Be("heartbeatInterval");
        }

        [Fact]
        public void SslStreamSettings_should_have_the_expected_nullability_and_behavior()
        {
            var type = typeof(SslStreamSettings);
            var ctor = PublicConstructor(type);
            var with = MatchingWith(type, ctor);
            foreach (var method in new MethodBase[] { ctor, with })
            {
                AssertOptionalArgs(method, NullabilityState.Nullable, "clientCertificateSelectionCallback", "serverCertificateValidationCallback");
                AssertOptionalArgs(method, NullabilityState.NotNull, "clientCertificates");
                OptionalArg(method, "clientCertificates").GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            }
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            AssertProperties(type, NullabilityState.Nullable, "ClientCertificateSelectionCallback", "ServerCertificateValidationCallback");
            AssertProperties(type, NullabilityState.NotNull, "ClientCertificates");

            // behavior
            var subject = new SslStreamSettings();
            subject.ClientCertificates.Should().BeEmpty();
            subject.ClientCertificateSelectionCallback.Should().BeNull();
            subject.ServerCertificateValidationCallback.Should().BeNull();

            RemoteCertificateValidationCallback validation = (sender, certificate, chain, errors) => true;
            LocalCertificateSelectionCallback selection = (sender, host, local, remote, issuers) => null;
            var changed = subject.With(clientCertificateSelectionCallback: selection, serverCertificateValidationCallback: validation);
            changed.ClientCertificateSelectionCallback.Should().BeSameAs(selection);
            changed.ServerCertificateValidationCallback.Should().BeSameAs(validation);
            changed.With(checkCertificateRevocation: true).ServerCertificateValidationCallback.Should().BeSameAs(validation);

            var reset = changed.With(clientCertificateSelectionCallback: null, serverCertificateValidationCallback: null);
            reset.ClientCertificateSelectionCallback.Should().BeNull();
            reset.ServerCertificateValidationCallback.Should().BeNull();

            Assert.Throws<ArgumentNullException>(() => new SslStreamSettings(clientCertificates: Optional.Enumerable<X509Certificate>(null))).ParamName.Should().Be("clientCertificates");
        }

        [Fact]
        public void TcpStreamSettings_should_have_the_expected_nullability_and_behavior()
        {
            var type = typeof(TcpStreamSettings);
            var ctor = PublicConstructor(type);
            var with = MatchingWith(type, ctor);
            foreach (var method in new MethodBase[] { ctor, with })
            {
                AssertOptionalArgs(method, NullabilityState.Nullable, "socketConfigurator");
            }
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            Param(InternalConstructor(type, 1), 0).WriteState.Should().Be(NullabilityState.NotNull);
            AssertProperties(type, NullabilityState.Nullable, "SocketConfigurator");

            // behavior
            var subject = new TcpStreamSettings();
            subject.SocketConfigurator.Should().BeNull();
            subject.ReadTimeout.Should().NotHaveValue();
            subject.WriteTimeout.Should().NotHaveValue();

            Action<Socket> configurator = socket => { };
            var changed = subject.With(socketConfigurator: configurator);
            changed.SocketConfigurator.Should().BeSameAs(configurator);
            changed.With(connectTimeout: TimeSpan.FromSeconds(1)).SocketConfigurator.Should().BeSameAs(configurator);
            new TcpStreamSettings(changed).SocketConfigurator.Should().BeSameAs(configurator);
            changed.With(socketConfigurator: null).SocketConfigurator.Should().BeNull();
        }

        [Fact]
        public void Socks5ProxyStreamSettings_should_have_the_expected_nullability_and_behavior()
        {
            var type = typeof(Socks5ProxyStreamSettings);
            var ctor = PublicConstructor(type);
            OptionalArg(ctor, "socks5ProxySettings").WriteState.Should().Be(NullabilityState.Nullable);
            var with = Method(type, "With", typeof(Socks5ProxySettings));
            Param(with, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            AssertProperties(type, NullabilityState.Nullable, "Socks5ProxySettings");

            // behavior
            var subject = new Socks5ProxyStreamSettings();
            subject.Socks5ProxySettings.Should().BeNull();
            var proxy = new Socks5ProxySettings("localhost");
            var changed = subject.With(proxy);
            changed.Socks5ProxySettings.Should().BeSameAs(proxy);
            changed.With(null).Socks5ProxySettings.Should().BeNull();
        }

        [Fact]
        public void LoggingSettings_should_have_the_expected_nullability_and_behavior()
        {
            var type = typeof(LoggingSettings);
            Param(PublicConstructor(type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            AssertProperties(type, NullabilityState.Nullable, "LoggerFactory");
            AssertEqualityMembersAcceptNull(type);

            // behavior
            var subject = new LoggingSettings();
            subject.LoggerFactory.Should().BeNull();
            subject.MaxDocumentSize.Should().Be(1000);
            var loggerFactory = NullLoggerFactory.Instance;
            var withFactory = new LoggingSettings(loggerFactory, 10);
            withFactory.LoggerFactory.Should().BeSameAs(loggerFactory);

            (subject == new LoggingSettings()).Should().BeTrue();
            (subject != withFactory).Should().BeTrue();
            withFactory.Equals(new LoggingSettings(loggerFactory, 10)).Should().BeTrue();
            subject.Equals((LoggingSettings)null).Should().BeFalse();
            subject.Equals((object)null).Should().BeFalse();
            (subject == null).Should().BeFalse();
            (null == subject).Should().BeFalse();
            ((LoggingSettings)null == null).Should().BeTrue();
        }

        [Fact]
        public void TracingOptions_should_have_the_expected_nullability_and_behavior()
        {
            var type = typeof(TracingOptions);
            AssertEqualityMembersAcceptNull(type);
            Return(Method(type, "Clone")).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            var subject = new TracingOptions { Disabled = true, QueryTextMaxLength = 5 };
            var clone = subject.Clone();
            clone.Should().NotBeSameAs(subject);
            (clone == subject).Should().BeTrue();
            clone.GetHashCode().Should().Be(subject.GetHashCode());
            (subject != new TracingOptions()).Should().BeTrue();
            subject.Equals((TracingOptions)null).Should().BeFalse();
            subject.Equals((object)null).Should().BeFalse();
            (subject == null).Should().BeFalse();
            ((TracingOptions)null == null).Should().BeTrue();
        }

        [Fact]
        public void CryptClientSettings_should_have_the_expected_nullability_and_behavior()
        {
            var type = typeof(CryptClientSettings);
            var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            ctors.Should().HaveCount(2);
            foreach (var ctor in ctors)
            {
                foreach (var name in new[] { "cryptSharedLibPath", "cryptSharedLibSearchPath", "encryptedFieldsMap", "kmsProviders", "schemaMap" })
                {
                    __context.Create(NamedParam(ctor, name)).WriteState.Should().Be(NullabilityState.Nullable, $"{ctor} {name}");
                }
            }
            AssertProperties(type, NullabilityState.Nullable, "CryptSharedLibPath", "CryptSharedLibSearchPath", "EncryptedFieldsMap", "KmsProviders", "SchemaMap");
            Param(Method(type, nameof(Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: every reference-typed setting may be null (ClientEncryption passes null for all but the KMS providers)
            var allNull = new CryptClientSettings(null, null, null, null, null, null, null);
            allNull.CryptSharedLibPath.Should().BeNull();
            allNull.CryptSharedLibSearchPath.Should().BeNull();
            allNull.EncryptedFieldsMap.Should().BeNull();
            allNull.KmsProviders.Should().BeNull();
            allNull.SchemaMap.Should().BeNull();
            allNull.KeyExpiration.Should().NotHaveValue();
            allNull.Equals(new CryptClientSettings(null, null, null, null, null, null, null, null)).Should().BeTrue();
            allNull.Equals(null).Should().BeFalse();

            var kmsProviders = new Dictionary<string, IReadOnlyDictionary<string, object>> { ["local"] = new Dictionary<string, object> { ["key"] = new byte[] { 1, 2 } } };
            var schemaMap = new Dictionary<string, BsonDocument> { ["db.coll"] = new BsonDocument("x", 1) };
            var full = new CryptClientSettings(true, "path", "$SYSTEM", schemaMap, false, kmsProviders, schemaMap, TimeSpan.FromSeconds(1));
            full.Equals(new CryptClientSettings(true, "path", "$SYSTEM", schemaMap, false, kmsProviders, schemaMap, TimeSpan.FromSeconds(1))).Should().BeTrue();
            full.Equals(allNull).Should().BeFalse();
            allNull.Equals(new CryptClientSettings(null, null, null, null, null, kmsProviders, null)).Should().BeFalse();
        }

        [Fact]
        public void LibraryInfo_should_have_the_expected_nullability_and_behavior()
        {
            var type = typeof(LibraryInfo);
            var ctor2 = Constructor(type, typeof(string), typeof(string));
            var ctor3 = Constructor(type, typeof(string), typeof(string), typeof(string));
            Param(ctor2, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor2, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor3, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor3, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor3, 2).WriteState.Should().Be(NullabilityState.Nullable);
            AssertProperties(type, NullabilityState.NotNull, "Name");
            AssertProperties(type, NullabilityState.Nullable, "Version", "Platform");
            AssertEqualityMembersAcceptNull(type);
            Return(Method(type, nameof(ToString))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: empty or whitespace optional values are normalized to null
            var nameOnly = new LibraryInfo("lib");
            nameOnly.Name.Should().Be("lib");
            nameOnly.Version.Should().BeNull();
            nameOnly.Platform.Should().BeNull();
            nameOnly.ToString().Should().Be("lib-");
            new LibraryInfo("lib", " ").Version.Should().BeNull();
            new LibraryInfo("lib", "1.0", "").Platform.Should().BeNull();
            var full = new LibraryInfo("lib", "1.0", "plat");
            full.ToString().Should().Be("lib-1.0-plat");
            (full == new LibraryInfo("lib", "1.0", "plat")).Should().BeTrue();
            (full != nameOnly).Should().BeTrue();
            full.Equals((LibraryInfo)null).Should().BeFalse();
            full.Equals((object)null).Should().BeFalse();
            (full == null).Should().BeFalse();
            ((LibraryInfo)null == null).Should().BeTrue();
            full.GetHashCode().Should().Be(new LibraryInfo("lib", "1.0", "plat").GetHashCode());

            // guards
            Assert.Throws<ArgumentNullException>(() => new LibraryInfo(null)).ParamName.Should().Be("name");
            Assert.Throws<ArgumentException>(() => new LibraryInfo("")).ParamName.Should().Be("name");
            Assert.Throws<ArgumentException>(() => new LibraryInfo("a|b")).ParamName.Should().Be("name");
            Assert.Throws<ArgumentException>(() => new LibraryInfo("lib", "1|2")).ParamName.Should().Be("version");
            Assert.Throws<ArgumentException>(() => new LibraryInfo("lib", "1.0", "p|q")).ParamName.Should().Be("platform");
        }

        // ---- Core/Configuration: ConnectionString ----

        private static readonly string[] __connectionStringNullableProperties =
        {
            "ApplicationName", "AuthMechanism", "AuthSource", "DatabaseName", "Password", "ProxyHost", "ProxyPassword", "ProxyUsername",
            "ReadPreferenceTags", "ReplicaSet", "SrvAllowedHostsSuffix", "SrvServiceName", "Username", "W"
        };

        // a DNS resolver that answers from fixed records, so Resolve/ResolveAsync can run without network access
        private sealed class FixedDnsResolver : IDnsResolver
        {
            private readonly List<SrvRecord> _srvRecords;
            private readonly List<TxtRecord> _txtRecords;

            public FixedDnsResolver(List<SrvRecord> srvRecords, List<TxtRecord> txtRecords)
            {
                _srvRecords = srvRecords;
                _txtRecords = txtRecords;
            }

            public List<SrvRecord> ResolveSrvRecords(string service, CancellationToken cancellation) => _srvRecords;
            public Task<List<SrvRecord>> ResolveSrvRecordsAsync(string service, CancellationToken cancellation) => Task.FromResult(_srvRecords);
            public List<TxtRecord> ResolveTxtRecords(string domainName, CancellationToken cancellation) => _txtRecords;
            public Task<List<TxtRecord>> ResolveTxtRecordsAsync(string domainName, CancellationToken cancellation) => Task.FromResult(_txtRecords);
        }

        [Fact]
        public void ConnectionString_members_should_have_the_expected_nullability()
        {
            var type = typeof(ConnectionString);
            AssertProperties(type, NullabilityState.Nullable, __connectionStringNullableProperties);
            AssertProperties(type, NullabilityState.NotNull, "AllOptionNames", "AllUnknownOptionNames", "AuthMechanismProperties", "Compressors", "Hosts");
            Property(type, "AllOptionNames").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "AllUnknownOptionNames").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "AuthMechanismProperties").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "AuthMechanismProperties").GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Compressors").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Hosts").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "ReadPreferenceTags").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var internalCtor = Constructor(type, typeof(string), typeof(bool), typeof(IDnsResolver));
            Param(internalCtor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(internalCtor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, typeof(string), typeof(bool)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var getOption = Method(type, "GetOption", typeof(string));
            Param(getOption, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(getOption).ReadState.Should().Be(NullabilityState.Nullable);

            Return(Method(type, "Resolve", typeof(CancellationToken))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "Resolve", typeof(bool), typeof(CancellationToken))).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var resolveAsync in new[] { Method(type, "ResolveAsync", typeof(CancellationToken)), Method(type, "ResolveAsync", typeof(bool), typeof(CancellationToken)) })
            {
                Return(resolveAsync).ReadState.Should().Be(NullabilityState.NotNull);
                Return(resolveAsync).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            }
            Return(Method(type, nameof(ToString))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "ToUnredactedString")).ReadState.Should().Be(NullabilityState.NotNull);

            // internal static helpers (also used by MongoUrlBuilder, MongoClientSettings and DnsMonitor)
            var normalize = Method(type, "NormalizeSrvAllowedHostsSuffix", typeof(string));
            Param(normalize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(normalize).ReadState.Should().Be(NullabilityState.NotNull);
            var tryNormalize = Method(type, "TryNormalizeSrvAllowedHostsSuffix", typeof(string), typeof(string).MakeByRefType(), typeof(string).MakeByRefType());
            Param(tryNormalize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(tryNormalize, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryNormalize.GetParameters()[1]).ReturnValue.Should().BeTrue();
            Param(tryNormalize, 2).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryNormalize.GetParameters()[2]).ReturnValue.Should().BeFalse();
            var tryNormalizeHostName = Method(type, "TryNormalizeHostName", typeof(string), typeof(string).MakeByRefType());
            Param(tryNormalizeHostName, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(tryNormalizeHostName, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryNormalizeHostName.GetParameters()[1]).ReturnValue.Should().BeTrue();
            var hasValidParentDomain = Method(type, "HasValidParentDomain", typeof(string), typeof(DnsEndPoint), typeof(string));
            Param(hasValidParentDomain, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(hasValidParentDomain, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(hasValidParentDomain, 2).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Theory]
        [InlineData("mongodb://localhost")]
        [InlineData("mongodb://localhost/")]
        [InlineData("mongodb://localhost/?connectTimeoutMS=1000")]
        public void ConnectionString_properties_should_be_null_when_absent_from_the_uri(string uri)
        {
            var subject = new ConnectionString(uri);

            foreach (var name in __connectionStringNullableProperties)
            {
                typeof(ConnectionString).GetProperty(name).GetValue(subject).Should().BeNull(name);
            }
            subject.Hosts.Should().Equal(new DnsEndPoint("localhost", 27017));
            subject.AuthMechanismProperties.Should().BeEmpty();
            subject.Compressors.Should().BeEmpty();
            subject.AllUnknownOptionNames.Should().BeEmpty();
            subject.GetOption("appname").Should().BeNull();
            subject.GetOption(null).Should().BeNull();
            subject.IsResolved.Should().BeTrue();
            subject.ToString().Should().NotBeNull();
            subject.ToUnredactedString().Should().Be(uri);
            subject.Resolve().Should().BeSameAs(subject);
            subject.ResolveAsync().GetAwaiter().GetResult().Should().BeSameAs(subject);
        }

        [Fact]
        public void ConnectionString_properties_should_be_non_null_when_present_in_the_uri()
        {
            var subject = new ConnectionString(
                "mongodb://user:pass@localhost,example.com:27018/db?appname=app&authMechanism=SCRAM-SHA-256&authSource=admin" +
                "&authMechanismProperties=SERVICE_NAME:other&replicaSet=rs&readPreferenceTags=dc:ny&w=majority&compressors=zlib,unknowncompressor" +
                "&proxyHost=proxy&proxyUsername=pu&proxyPassword=pp&unknownOption=1");

            subject.ApplicationName.Should().Be("app");
            subject.AuthMechanism.Should().Be("SCRAM-SHA-256");
            subject.AuthSource.Should().Be("admin");
            subject.DatabaseName.Should().Be("db");
            subject.Username.Should().Be("user");
            subject.Password.Should().Be("pass");
            subject.ReplicaSet.Should().Be("rs");
            subject.ProxyHost.Should().Be("proxy");
            subject.ProxyUsername.Should().Be("pu");
            subject.ProxyPassword.Should().Be("pp");
            subject.ReadPreferenceTags.Should().Equal(new TagSet(new[] { new Tag("dc", "ny") }));
            subject.W.Should().Be(WriteConcern.WValue.Parse("majority"));
            subject.AuthMechanismProperties.Should().Equal(new Dictionary<string, string> { ["SERVICE_NAME"] = "other" });
            subject.Compressors.Select(c => c.Type).Should().Equal(CompressorType.Zlib);
            subject.AllUnknownOptionNames.Should().BeEquivalentTo("compressors", "unknownOption");
            subject.AllOptionNames.Should().Contain("appname").And.NotContainNulls();
            subject.GetOption("APPNAME").Should().Be("app");
            subject.Hosts.Should().Equal(new DnsEndPoint("localhost", 27017), new DnsEndPoint("example.com", 27018));
            subject.ToString().Should().NotContain("pass");
            subject.ToUnredactedString().Should().Contain("user:pass@");

            // a username without a password; an empty password is not null
            var userOnly = new ConnectionString("mongodb://user@localhost");
            userOnly.Username.Should().Be("user");
            userOnly.Password.Should().BeNull();
            new ConnectionString("mongodb://user:@localhost").Password.Should().Be("");

            // the legacy safe option sets W without a w option
            new ConnectionString("mongodb://localhost/?safe=true").W.Should().Be(WriteConcern.WValue.Parse("1"));
        }

        [Fact]
        public void ConnectionString_srv_scheme_should_parse_and_resolve_without_dns()
        {
            var uri = "mongodb+srv://test5.test.build.10gen.cc/?srvServiceName=custom&srvAllowedHostsSuffix=build.10gen.cc";
            var unresolved = new ConnectionString(uri);
            unresolved.Scheme.Should().Be(ConnectionStringScheme.MongoDBPlusSrv);
            unresolved.IsResolved.Should().BeFalse();
            unresolved.Tls.Should().BeTrue(); // implied by the srv scheme
            unresolved.SrvServiceName.Should().Be("custom");
            unresolved.SrvAllowedHostsSuffix.Should().Be("build.10gen.cc");
            unresolved.ReplicaSet.Should().BeNull();
            unresolved.AuthSource.Should().BeNull();

            var resolver = new FixedDnsResolver(
                new List<SrvRecord> { new SrvRecord(new DnsEndPoint("localhost.test.build.10gen.cc", 27017), TimeSpan.FromMinutes(1)) },
                new List<TxtRecord> { new TxtRecord(new List<string> { "replicaSet=repl0&authSource=thisDB" }) });
            var subject = new ConnectionString(uri, false, resolver);

            foreach (var resolved in new[] { subject.Resolve(), subject.ResolveAsync().GetAwaiter().GetResult() })
            {
                resolved.Should().NotBeNull();
                resolved.IsResolved.Should().BeTrue();
                resolved.Scheme.Should().Be(ConnectionStringScheme.MongoDB);
                resolved.Hosts.Should().Equal(new DnsEndPoint("localhost.test.build.10gen.cc", 27017));
                resolved.ReplicaSet.Should().Be("repl0");
                resolved.AuthSource.Should().Be("thisDB");
                resolved.SrvServiceName.Should().Be("custom");
            }

            foreach (var resolved in new[] { subject.Resolve(resolveHosts: false), subject.ResolveAsync(resolveHosts: false).GetAwaiter().GetResult() })
            {
                resolved.IsResolved.Should().BeTrue();
                resolved.Scheme.Should().Be(ConnectionStringScheme.MongoDBPlusSrv);
                resolved.Hosts.Should().Equal(new DnsEndPoint("test5.test.build.10gen.cc", 53));
                resolved.ReplicaSet.Should().Be("repl0");
            }

            // without a TXT record the TXT-only options stay null
            var noTxt = new ConnectionString("mongodb+srv://test5.test.build.10gen.cc", false, new FixedDnsResolver(
                new List<SrvRecord> { new SrvRecord(new DnsEndPoint("localhost.test.build.10gen.cc", 27017), TimeSpan.FromMinutes(1)) },
                new List<TxtRecord>()));
            var resolvedNoTxt = noTxt.Resolve();
            resolvedNoTxt.ReplicaSet.Should().BeNull();
            resolvedNoTxt.AuthSource.Should().BeNull();
            resolvedNoTxt.SrvServiceName.Should().BeNull();
        }

        [Fact]
        public void ConnectionString_guards_and_static_helpers_should_match_the_annotations()
        {
            Assert.Throws<ArgumentNullException>(() => new ConnectionString(null)).ParamName.Should().Be("connectionString");
            Assert.Throws<ArgumentNullException>(() => new ConnectionString("mongodb://localhost", false, null)).ParamName.Should().Be("dnsResolver");
            Assert.Throws<MongoConfigurationException>(() => new ConnectionString(""));

            ConnectionString.TryNormalizeSrvAllowedHostsSuffix("Example.COM.", out var suffix, out var errorMessage).Should().BeTrue();
            suffix.Should().Be(".example.com");
            errorMessage.Should().BeNull();
            ConnectionString.TryNormalizeSrvAllowedHostsSuffix("com", out suffix, out errorMessage).Should().BeFalse();
            suffix.Should().BeNull();
            errorMessage.Should().NotBeNull();
            ConnectionString.TryNormalizeSrvAllowedHostsSuffix("...", out suffix, out errorMessage).Should().BeFalse();
            suffix.Should().BeNull();
            errorMessage.Should().NotBeNull();
            ConnectionString.NormalizeSrvAllowedHostsSuffix("example.com").Should().Be(".example.com");
            Assert.Throws<MongoConfigurationException>(() => ConnectionString.NormalizeSrvAllowedHostsSuffix("com"));

            ConnectionString.TryNormalizeHostName("Host.Example.COM.", out var host).Should().BeTrue();
            host.Should().Be("host.example.com");
            ConnectionString.TryNormalizeHostName(".", out host).Should().BeFalse();
            host.Should().BeNull();
            ConnectionString.TryNormalizeHostName("a b.com", out host).Should().BeFalse();
            host.Should().BeNull();

            ConnectionString.HasValidParentDomain("test.build.10gen.cc", new DnsEndPoint("a.test.build.10gen.cc", 27017), null).Should().BeTrue();
            ConnectionString.HasValidParentDomain("test.build.10gen.cc", new DnsEndPoint("a.example.com", 27017), null).Should().BeFalse();
            ConnectionString.HasValidParentDomain("test.build.10gen.cc", new DnsEndPoint("a.example.com", 27017), ".example.com").Should().BeTrue();
        }

        // ---- Core/Configuration: ClusterBuilder and ClusterBuilderExtensions ----

        private static readonly (string Name, Type Settings, NullabilityState Input, NullabilityState Output, bool Guarded)[] __clusterBuilderConfigurators =
        {
            ("ConfigureCluster", typeof(ClusterSettings), NullabilityState.NotNull, NullabilityState.NotNull, true),
            ("ConfigureConnection", typeof(ConnectionSettings), NullabilityState.NotNull, NullabilityState.NotNull, true),
            ("ConfigureConnectionPool", typeof(ConnectionPoolSettings), NullabilityState.NotNull, NullabilityState.NotNull, true),
            ("ConfigureLoggingSettings", typeof(LoggingSettings), NullabilityState.Nullable, NullabilityState.Nullable, true),
            ("ConfigureTracingOptions", typeof(TracingOptions), NullabilityState.Nullable, NullabilityState.Nullable, true),
            ("ConfigureServer", typeof(ServerSettings), NullabilityState.NotNull, NullabilityState.NotNull, false),
            ("ConfigureSsl", typeof(SslStreamSettings), NullabilityState.NotNull, NullabilityState.Nullable, false),
            ("ConfigureTcp", typeof(TcpStreamSettings), NullabilityState.NotNull, NullabilityState.NotNull, true),
            ("ConfigureSocks5Proxy", typeof(Socks5ProxyStreamSettings), NullabilityState.NotNull, NullabilityState.Nullable, true)
        };

        private static MethodInfo ClusterBuilderConfigurator(string name, Type settings) =>
            Method(typeof(ClusterBuilder), name, typeof(Func<,>).MakeGenericType(settings, settings));

        [Fact]
        public void ClusterBuilder_members_should_have_the_expected_nullability()
        {
            var type = typeof(ClusterBuilder);
            foreach (var (name, settings, input, output, _) in __clusterBuilderConfigurators)
            {
                var method = ClusterBuilderConfigurator(name, settings);
                var configurator = Param(method, 0);
                configurator.WriteState.Should().Be(NullabilityState.NotNull, name);
                configurator.GenericTypeArguments[0].ReadState.Should().Be(input, $"{name} configurator input");
                configurator.GenericTypeArguments[1].ReadState.Should().Be(output, $"{name} configurator output");
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            var subscribeGeneric = type.GetMethods().Single(m => m.Name == "Subscribe" && m.IsGenericMethodDefinition);
            Param(subscribeGeneric, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(subscribeGeneric).ReadState.Should().Be(NullabilityState.NotNull);
            var subscribe = Method(type, "Subscribe", typeof(IEventSubscriber));
            Param(subscribe, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(subscribe).ReadState.Should().Be(NullabilityState.NotNull);
            var registerStreamFactory = Method(type, "RegisterStreamFactory", typeof(Func<IStreamFactory, IStreamFactory>));
            Param(registerStreamFactory, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(registerStreamFactory).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "BuildCluster")).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void ClusterBuilder_behavior_should_match_the_annotations()
        {
            // guarded configurators throw ArgumentNullException; ConfigureServer and ConfigureSsl are unguarded and throw NullReferenceException (unchanged)
            foreach (var (name, settings, _, _, guarded) in __clusterBuilderConfigurators)
            {
                var method = ClusterBuilderConfigurator(name, settings);
                var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(new ClusterBuilder(), new object[] { null })).InnerException;
                if (guarded)
                {
                    exception.Should().BeOfType<ArgumentNullException>(name).Which.ParamName.Should().Be("configurator");
                }
                else
                {
                    exception.Should().BeOfType<NullReferenceException>(name);
                }
            }
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().Subscribe<ClusterOpenedEvent>(null)).ParamName.Should().Be("handler");
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().Subscribe((IEventSubscriber)null)).ParamName.Should().Be("subscriber");
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().RegisterStreamFactory(null)).ParamName.Should().Be("wrapper");

            var subject = new ClusterBuilder();

            // logging settings and tracing options start out null: the first configurator receives null and may return null
            var loggingInput = new LoggingSettings();
            subject.ConfigureLoggingSettings(s => { loggingInput = s; return null; }).Should().BeSameAs(subject);
            loggingInput.Should().BeNull();
            var tracingInput = new TracingOptions();
            subject.ConfigureTracingOptions(s => { tracingInput = s; return null; }).Should().BeSameAs(subject);
            tracingInput.Should().BeNull();
            var loggingSettings = new LoggingSettings(NullLoggerFactory.Instance);
            subject.ConfigureLoggingSettings(_ => loggingSettings);
            subject.ConfigureLoggingSettings(s => { loggingInput = s; return s; });
            loggingInput.Should().BeSameAs(loggingSettings);

            // the SSL and SOCKS5 configurators receive default settings on the first call; a null result leaves them unconfigured
            SslStreamSettings sslInput = null;
            subject.ConfigureSsl(s => { sslInput = s; return null; }).Should().BeSameAs(subject);
            sslInput.Should().NotBeNull();
            Reflector.GetFieldValue(subject, "_sslStreamSettings").Should().BeNull();
            Socks5ProxyStreamSettings socks5Input = null;
            subject.ConfigureSocks5Proxy(s => { socks5Input = s; return null; }).Should().BeSameAs(subject);
            socks5Input.Should().NotBeNull();
            Reflector.GetFieldValue(subject, "_socks5ProxyStreamSettings").Should().BeNull();

            // the other configurators receive the current, non-null settings
            ClusterSettings clusterInput = null;
            subject.ConfigureCluster(s => clusterInput = s).Should().BeSameAs(subject);
            clusterInput.Should().NotBeNull();
            ServerSettings serverInput = null;
            subject.ConfigureServer(s => serverInput = s).Should().BeSameAs(subject);
            serverInput.Should().NotBeNull();
            TcpStreamSettings tcpInput = null;
            subject.ConfigureTcp(s => tcpInput = s).Should().BeSameAs(subject);
            tcpInput.Should().NotBeNull();

            // building does not connect
            using var cluster = subject.BuildCluster();
            cluster.Should().NotBeNull();
        }

        [Fact]
        public void ClusterBuilderExtensions_members_should_have_the_expected_nullability()
        {
            var type = typeof(ClusterBuilderExtensions);
            foreach (var connectionStringType in new[] { typeof(string), typeof(ConnectionString) })
            {
                var withoutServerApi = Method(type, "ConfigureWithConnectionString", typeof(ClusterBuilder), connectionStringType);
                var withServerApi = Method(type, "ConfigureWithConnectionString", typeof(ClusterBuilder), connectionStringType, typeof(ServerApi));
                foreach (var method in new[] { withoutServerApi, withServerApi })
                {
                    Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
                    Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull);
                }
                Param(withServerApi, 2).WriteState.Should().Be(NullabilityState.Nullable);
            }
            foreach (var name in new[] { "TraceWith", "TraceCommandsWith" })
            {
                var method = Method(type, name, typeof(ClusterBuilder), typeof(TraceSource));
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
                Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            }
        }

        [Fact]
        public void ClusterBuilderExtensions_behavior_should_match_the_annotations()
        {
            // guards
            Assert.Throws<ArgumentNullException>(() => ((ClusterBuilder)null).ConfigureWithConnectionString("mongodb://localhost")).ParamName.Should().Be("builder");
            Assert.Throws<ArgumentNullException>(() => ((ClusterBuilder)null).ConfigureWithConnectionString(new ConnectionString("mongodb://localhost"))).ParamName.Should().Be("builder");
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().ConfigureWithConnectionString((string)null)).ParamName.Should().Be("connectionString");
            Assert.Throws<ArgumentException>(() => new ClusterBuilder().ConfigureWithConnectionString("")).ParamName.Should().Be("connectionString");
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().ConfigureWithConnectionString((string)null, null)).ParamName.Should().Be("connectionString");
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().ConfigureWithConnectionString((ConnectionString)null)).ParamName.Should().Be("connectionString");
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().TraceWith(null)).ParamName.Should().Be("traceSource");
            Assert.Throws<ArgumentNullException>(() => new ClusterBuilder().TraceCommandsWith(null)).ParamName.Should().Be("traceSource");
            Assert.Throws<ArgumentNullException>(() => ((ClusterBuilder)null).TraceWith(new TraceSource("x"))).ParamName.Should().Be("builder");

            // a minimal connection string leaves the optional settings unset
            var minimal = new ClusterBuilder();
            minimal.ConfigureWithConnectionString("mongodb://localhost", serverApi: null).Should().BeSameAs(minimal);
            var minimalCluster = (ClusterSettings)Reflector.GetFieldValue(minimal, "_clusterSettings");
            minimalCluster.ReplicaSetName.Should().BeNull();
            minimalCluster.ServerApi.Should().BeNull();
            var minimalConnection = (ConnectionSettings)Reflector.GetFieldValue(minimal, "_connectionSettings");
            minimalConnection.ApplicationName.Should().BeNull();
            minimalConnection.AuthenticatorFactory.Should().BeNull();
            Reflector.GetFieldValue(minimal, "_sslStreamSettings").Should().BeNull();
            Reflector.GetFieldValue(minimal, "_socks5ProxyStreamSettings").Should().BeNull();

            // a full connection string configures them
            var serverApi = new ServerApi(ServerApiVersion.V1);
            var full = new ClusterBuilder();
            full.ConfigureWithConnectionString(
                    new ConnectionString("mongodb://user:pass@localhost/db?appname=app&replicaSet=rs&tls=true&tlsInsecure=true&proxyHost=proxy&proxyUsername=pu&proxyPassword=pp"),
                    serverApi)
                .Should().BeSameAs(full);
            var fullCluster = (ClusterSettings)Reflector.GetFieldValue(full, "_clusterSettings");
            fullCluster.ReplicaSetName.Should().Be("rs");
            fullCluster.ServerApi.Should().BeSameAs(serverApi);
            var fullConnection = (ConnectionSettings)Reflector.GetFieldValue(full, "_connectionSettings");
            fullConnection.ApplicationName.Should().Be("app");
            fullConnection.AuthenticatorFactory.Should().NotBeNull();
            ((SslStreamSettings)Reflector.GetFieldValue(full, "_sslStreamSettings")).ServerCertificateValidationCallback.Should().NotBeNull();
            ((Socks5ProxyStreamSettings)Reflector.GetFieldValue(full, "_socks5ProxyStreamSettings")).Socks5ProxySettings.Host.Should().Be("proxy");

            var traced = new ClusterBuilder();
            traced.TraceWith(new TraceSource("x")).Should().BeSameAs(traced);
            traced.TraceCommandsWith(new TraceSource("y")).Should().BeSameAs(traced);
        }

        // Task 4: connection and connection-pool events (Core/Events/Connection*.cs).
        private static readonly string[] __connectionEventTypeNames =
        {
            "ConnectionCheckOutFailedReason", "ConnectionClosedEvent", "ConnectionClosedReason", "ConnectionClosingEvent",
            "ConnectionCreatedEvent", "ConnectionFailedEvent", "ConnectionOpenedEvent", "ConnectionOpeningEvent",
            "ConnectionOpeningFailedEvent", "ConnectionPoolAddedConnectionEvent", "ConnectionPoolAddingConnectionEvent",
            "ConnectionPoolCheckedInConnectionEvent", "ConnectionPoolCheckedOutConnectionEvent", "ConnectionPoolCheckingInConnectionEvent",
            "ConnectionPoolCheckingOutConnectionEvent", "ConnectionPoolCheckingOutConnectionFailedEvent", "ConnectionPoolClearedEvent",
            "ConnectionPoolClearingEvent", "ConnectionPoolClosedEvent", "ConnectionPoolClosingEvent", "ConnectionPoolOpenedEvent",
            "ConnectionPoolOpeningEvent", "ConnectionPoolReadyEvent", "ConnectionPoolRemovedConnectionEvent",
            "ConnectionPoolRemovingConnectionEvent", "ConnectionReceivedMessageEvent", "ConnectionReceivingMessageEvent",
            "ConnectionReceivingMessageFailedEvent", "ConnectionSendingMessagesEvent", "ConnectionSendingMessagesFailedEvent",
            "ConnectionSentMessagesEvent"
        };

        // Reference-typed constructor parameters ("Type(param)") and properties ("Type.Property") expected to be nullable.
        // Empty on purpose: every in-repo creator passes a non-null ConnectionId/ServerId/settings/caught exception,
        // and default(TEvent) is outside the contract.
        private static readonly HashSet<string> __connectionEventNullableMembers = new HashSet<string>();

        public static IEnumerable<object[]> ConnectionEventStructTypes() =>
            __connectionEventTypeNames
                .Select(name => typeof(ConnectionOpeningEvent).Assembly.GetType("MongoDB.Driver.Core.Events." + name, throwOnError: true))
                .Where(type => !type.IsEnum)
                .Select(type => new object[] { type });

        [Fact]
        public void Connection_event_files_should_declare_the_expected_public_types()
        {
            var actual = typeof(ConnectionOpeningEvent).Assembly.GetExportedTypes()
                .Where(t => t.Namespace == "MongoDB.Driver.Core.Events" && t.Name.StartsWith("Connection"))
                .Select(t => t.Name);

            actual.Should().BeEquivalentTo(__connectionEventTypeNames);
            ConnectionEventStructTypes().Should().HaveCount(29);
        }

        [Theory]
        [MemberData(nameof(ConnectionEventStructTypes))]
        public void Connection_event_members_should_have_the_expected_nullability(Type type)
        {
            type.IsValueType.Should().BeTrue();
            var referenceMembers = 0;

            foreach (var constructor in type.GetConstructors())
            {
                foreach (var parameter in constructor.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    var expected = __connectionEventNullableMembers.Contains($"{type.Name}({parameter.Name})") ? NullabilityState.Nullable : NullabilityState.NotNull;
                    __context.Create(parameter).WriteState.Should().Be(expected, $"{type.Name}({parameter.Name})");
                    referenceMembers++;
                }
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.PropertyType.IsValueType)
                {
                    // value types are unchanged; the optional ones are already Nullable<T>
                    var isOptional = property.Name is "OperationId" or "ServiceId";
                    (Nullable.GetUnderlyingType(property.PropertyType) != null).Should().Be(isOptional, $"{type.Name}.{property.Name}");
                    continue;
                }

                var expected = __connectionEventNullableMembers.Contains($"{type.Name}.{property.Name}") ? NullabilityState.Nullable : NullabilityState.NotNull;
                __context.Create(property).ReadState.Should().Be(expected, $"{type.Name}.{property.Name}");
                referenceMembers++;
            }

            referenceMembers.Should().BeGreaterThan(0);

            // no Equals/GetHashCode/ToString overrides: the ValueType members (BCL-annotated) apply
            type.GetMethod("Equals", new[] { typeof(object) }).DeclaringType.Should().Be(typeof(ValueType));
            type.GetMethod("GetHashCode", Type.EmptyTypes).DeclaringType.Should().Be(typeof(ValueType));
            type.GetMethod("ToString", Type.EmptyTypes).DeclaringType.Should().Be(typeof(ValueType));
        }

        [Fact]
        public void Connection_lifecycle_events_should_expose_their_constructor_arguments()
        {
            var serverId = new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017));
            var connectionId = new ConnectionId(serverId, 2);
            var settings = new ConnectionSettings();
            var exception = new InvalidOperationException();

            var opening = new ConnectionOpeningEvent(connectionId, settings, 3);
            opening.ConnectionId.Should().BeSameAs(connectionId);
            opening.ServerId.Should().BeSameAs(serverId);
            opening.ClusterId.Should().BeSameAs(serverId.ClusterId);
            opening.ConnectionSettings.Should().BeSameAs(settings);
            opening.OperationId.Should().Be(3);
            opening.ToString().Should().NotBeNull();

            var opened = new ConnectionOpenedEvent(connectionId, settings, TimeSpan.FromSeconds(1), null);
            opened.ConnectionSettings.Should().BeSameAs(settings);
            opened.Duration.Should().Be(TimeSpan.FromSeconds(1));
            opened.OperationId.Should().NotHaveValue();

            var failed = new ConnectionOpeningFailedEvent(connectionId, settings, exception, 3);
            failed.Exception.Should().BeSameAs(exception);
            failed.ConnectionId.Should().BeSameAs(connectionId);
            new ConnectionFailedEvent(connectionId, exception).Exception.Should().BeSameAs(exception);
            new ConnectionCreatedEvent(connectionId, settings, 3).ConnectionSettings.Should().BeSameAs(settings);
            new ConnectionClosingEvent(connectionId, 3).ServerId.Should().BeSameAs(serverId);
            new ConnectionClosedEvent(connectionId, TimeSpan.Zero, null).ClusterId.Should().BeSameAs(serverId.ClusterId);

            // unguarded (unchanged): a null ConnectionId is stored, and the derived ids throw NullReferenceException
            var unguarded = new ConnectionOpeningEvent(null, null, null);
            unguarded.ConnectionId.Should().BeNull();
            unguarded.ConnectionSettings.Should().BeNull();
            Assert.Throws<NullReferenceException>(() => unguarded.ServerId);
            Assert.Throws<NullReferenceException>(() => unguarded.ClusterId);
        }

        [Fact]
        public void Connection_pool_events_should_expose_their_constructor_arguments_and_guard_server_id()
        {
            var serverId = new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017));
            var connectionId = new ConnectionId(serverId, 2);
            var poolSettings = new ConnectionPoolSettings();
            var exception = new TimeoutException();
            var serviceId = ObjectId.GenerateNewId();

            var opened = new ConnectionPoolOpenedEvent(serverId, poolSettings);
            opened.ServerId.Should().BeSameAs(serverId);
            opened.ClusterId.Should().BeSameAs(serverId.ClusterId);
            opened.ConnectionPoolSettings.Should().BeSameAs(poolSettings);
            opened.ToString().Should().NotBeNull();
            new ConnectionPoolReadyEvent(serverId, poolSettings).ConnectionPoolSettings.Should().BeSameAs(poolSettings);
            new ConnectionPoolClosedEvent(serverId).ServerId.Should().BeSameAs(serverId);

            var checkOutFailed = new ConnectionPoolCheckingOutConnectionFailedEvent(serverId, exception, 3, TimeSpan.FromSeconds(1), ConnectionCheckOutFailedReason.Timeout);
            checkOutFailed.Exception.Should().BeSameAs(exception);
            checkOutFailed.Reason.Should().Be(ConnectionCheckOutFailedReason.Timeout);
            checkOutFailed.Duration.Should().Be(TimeSpan.FromSeconds(1));
            checkOutFailed.OperationId.Should().Be(3);

            var checkedOut = new ConnectionPoolCheckedOutConnectionEvent(connectionId, TimeSpan.Zero, null);
            checkedOut.ConnectionId.Should().BeSameAs(connectionId);
            checkedOut.ServerId.Should().BeSameAs(serverId);
            new ConnectionPoolAddingConnectionEvent(serverId, 3).ServerId.Should().BeSameAs(serverId);

            var cleared = new ConnectionPoolClearedEvent(serverId, poolSettings, serviceId, closeInUseConnections: true);
            cleared.ServiceId.Should().Be(serviceId);
            cleared.CloseInUseConnections.Should().BeTrue();
            cleared.ConnectionPoolSettings.Should().BeSameAs(poolSettings);
            new ConnectionPoolClearingEvent(serverId, poolSettings).ServiceId.Should().BeNull();

            // the clearing/cleared events guard serverId (every overload chains to the guarded one)
            Assert.Throws<ArgumentNullException>(() => new ConnectionPoolClearedEvent(null, poolSettings)).ParamName.Should().Be("serverId");
            Assert.Throws<ArgumentNullException>(() => new ConnectionPoolClearedEvent(null, poolSettings, serviceId, false)).ParamName.Should().Be("serverId");
            Assert.Throws<ArgumentNullException>(() => new ConnectionPoolClearingEvent(null, poolSettings)).ParamName.Should().Be("serverId");
            Assert.Throws<ArgumentNullException>(() => new ConnectionPoolClearingEvent(null, poolSettings, serviceId, false)).ParamName.Should().Be("serverId");

            // the other pool events guard nothing (unchanged)
            new ConnectionPoolOpenedEvent(null, null).ServerId.Should().BeNull();
        }

        [Fact]
        public void Connection_message_events_should_expose_their_constructor_arguments()
        {
            var serverId = new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017));
            var connectionId = new ConnectionId(serverId, 2);
            var exception = new IOException();

            var sent = new ConnectionSentMessagesEvent(connectionId, 4, 100, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 3);
            sent.ConnectionId.Should().BeSameAs(connectionId);
            sent.RequestId.Should().Be(4);
            sent.Duration.Should().Be(TimeSpan.FromSeconds(3));
            sent.ToString().Should().NotBeNull();

            var received = new ConnectionReceivedMessageEvent(connectionId, 4, 100, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), null);
            received.ResponseTo.Should().Be(4);
            received.ServerId.Should().BeSameAs(serverId);

            new ConnectionSendingMessagesFailedEvent(connectionId, 4, exception, 3).Exception.Should().BeSameAs(exception);
            new ConnectionReceivingMessageFailedEvent(connectionId, 4, exception, 3).Exception.Should().BeSameAs(exception);
            new ConnectionSendingMessagesEvent(connectionId, 4, 3).ClusterId.Should().BeSameAs(serverId.ClusterId);
            new ConnectionReceivingMessageEvent(connectionId, 4, null).OperationId.Should().NotHaveValue();
        }

        // Task 5: cluster, server, command and SDAM events (Core/Events/{Cluster,Command,Server,Sdam}*.cs) and subscribers.
        private static readonly string[] __otherEventTypeNames =
        {
            "ClusterAddedServerEvent", "ClusterAddingServerEvent", "ClusterClosedEvent", "ClusterClosingEvent",
            "ClusterDescriptionChangedEvent", "ClusterOpenedEvent", "ClusterOpeningEvent", "ClusterRemovedServerEvent",
            "ClusterRemovingServerEvent", "ClusterSelectedServerEvent", "ClusterSelectingServerEvent", "ClusterSelectingServerFailedEvent",
            "CommandFailedEvent", "CommandStartedEvent", "CommandSucceededEvent",
            "SdamInformationEvent",
            "ServerClosedEvent", "ServerClosingEvent", "ServerDescriptionChangedEvent", "ServerHeartbeatFailedEvent",
            "ServerHeartbeatStartedEvent", "ServerHeartbeatSucceededEvent", "ServerOpenedEvent", "ServerOpeningEvent"
        };

        // Reference-typed constructor parameters ("Type(param)") and properties ("Type.Property") expected to be nullable;
        // every other reference-typed member of the 24 structs is non-null (guarded, or every in-repo product creator passes
        // non-null and the member is required; default(TEvent) is outside the contract):
        // - operationName: EventContext.OperationName is null outside an operation scope (BeginOperation() passes no name and the
        //   disposers reset it to null), and Cluster/LoadBalancedCluster pass it straight through;
        // - reply: the 3-argument ServerHeartbeatSucceededEvent constructor passes null;
        // - arg0: a string.Format argument (null formats as an empty string, as string.Format(string, object?) declares).
        private static readonly HashSet<string> __otherEventNullableMembers = new HashSet<string>
        {
            "ClusterSelectingServerEvent(operationName)", "ClusterSelectingServerEvent.OperationName",
            "ClusterSelectedServerEvent(operationName)", "ClusterSelectedServerEvent.OperationName",
            "ClusterSelectingServerFailedEvent(operationName)", "ClusterSelectingServerFailedEvent.OperationName",
            "ServerHeartbeatSucceededEvent(reply)", "ServerHeartbeatSucceededEvent.Reply",
            "SdamInformationEvent(arg0)"
        };

        public static IEnumerable<object[]> OtherEventStructTypes() =>
            __otherEventTypeNames
                .Select(name => typeof(ClusterOpeningEvent).Assembly.GetType("MongoDB.Driver.Core.Events." + name, throwOnError: true))
                .Select(type => new object[] { type });

        [Fact]
        public void Cluster_server_command_and_sdam_event_files_should_declare_the_expected_public_types()
        {
            var actual = typeof(ClusterOpeningEvent).Assembly.GetExportedTypes()
                .Where(t => t.Namespace == "MongoDB.Driver.Core.Events" &&
                    (t.Name.StartsWith("Cluster") || t.Name.StartsWith("Command") || t.Name.StartsWith("Server") || t.Name.StartsWith("Sdam")))
                .Select(t => t.Name);

            actual.Should().BeEquivalentTo(__otherEventTypeNames);
            OtherEventStructTypes().Should().HaveCount(24);
            OtherEventStructTypes().Select(row => (Type)row[0]).Should().OnlyContain(t => t.IsValueType && !t.IsEnum);
        }

        [Theory]
        [MemberData(nameof(OtherEventStructTypes))]
        public void Cluster_server_command_and_sdam_event_members_should_have_the_expected_nullability(Type type)
        {
            type.IsValueType.Should().BeTrue();
            var referenceMembers = 0;

            foreach (var constructor in type.GetConstructors())
            {
                foreach (var parameter in constructor.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    var expected = __otherEventNullableMembers.Contains($"{type.Name}({parameter.Name})") ? NullabilityState.Nullable : NullabilityState.NotNull;
                    __context.Create(parameter).WriteState.Should().Be(expected, $"{type.Name}({parameter.Name})");
                    referenceMembers++;
                }
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.PropertyType.IsValueType)
                {
                    // value types are unchanged; the optional ones are already Nullable<T>
                    var isOptional = property.Name is "OperationId" or "ServiceId";
                    (Nullable.GetUnderlyingType(property.PropertyType) != null).Should().Be(isOptional, $"{type.Name}.{property.Name}");
                    continue;
                }

                var expected = __otherEventNullableMembers.Contains($"{type.Name}.{property.Name}") ? NullabilityState.Nullable : NullabilityState.NotNull;
                __context.Create(property).ReadState.Should().Be(expected, $"{type.Name}.{property.Name}");
                referenceMembers++;
            }

            referenceMembers.Should().BeGreaterThan(0);

            // no Equals/GetHashCode overrides; only SdamInformationEvent overrides ToString (non-null), the others inherit ValueType's
            type.GetMethod("Equals", new[] { typeof(object) }).DeclaringType.Should().Be(typeof(ValueType));
            type.GetMethod("GetHashCode", Type.EmptyTypes).DeclaringType.Should().Be(typeof(ValueType));
            var toString = type.GetMethod("ToString", Type.EmptyTypes);
            if (type == typeof(SdamInformationEvent))
            {
                toString.DeclaringType.Should().Be(type);
                Return(toString).ReadState.Should().Be(NullabilityState.NotNull);
            }
            else
            {
                toString.DeclaringType.Should().Be(typeof(ValueType));
            }
        }

        [Fact]
        public void Command_events_should_guard_and_expose_their_constructor_arguments()
        {
            var serverId = new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017));
            var connectionId = new ConnectionId(serverId, 2);
            var databaseNamespace = new DatabaseNamespace("db");
            var command = new BsonDocument("ping", 1);
            var reply = new BsonDocument("ok", 1);
            var exception = new InvalidOperationException();
            var serviceId = ObjectId.GenerateNewId();

            var started = new CommandStartedEvent("ping", command, databaseNamespace, 3, 4, connectionId, serviceId);
            started.CommandName.Should().Be("ping");
            started.Command.Should().BeSameAs(command);
            started.DatabaseNamespace.Should().BeSameAs(databaseNamespace);
            started.OperationId.Should().Be(3);
            started.RequestId.Should().Be(4);
            started.ConnectionId.Should().BeSameAs(connectionId);
            started.ServiceId.Should().Be(serviceId);
            new CommandStartedEvent("ping", command, databaseNamespace, null, 4, connectionId).ServiceId.Should().BeNull();

            var succeeded = new CommandSucceededEvent("ping", reply, databaseNamespace, null, 4, connectionId, TimeSpan.FromSeconds(1));
            succeeded.Reply.Should().BeSameAs(reply);
            succeeded.OperationId.Should().NotHaveValue();
            succeeded.ServiceId.Should().BeNull();
            succeeded.Duration.Should().Be(TimeSpan.FromSeconds(1));

            var failed = new CommandFailedEvent("ping", databaseNamespace, exception, 3, 4, connectionId, serviceId, TimeSpan.Zero);
            failed.Failure.Should().BeSameAs(exception);
            failed.ServiceId.Should().Be(serviceId);
            failed.ConnectionId.Should().BeSameAs(connectionId);

            // every reference-typed constructor argument is guarded (both overloads of each event)
            Assert.Throws<ArgumentNullException>(() => new CommandStartedEvent(null, command, databaseNamespace, 3, 4, connectionId)).ParamName.Should().Be("commandName");
            Assert.Throws<ArgumentException>(() => new CommandStartedEvent("", command, databaseNamespace, 3, 4, connectionId)).ParamName.Should().Be("commandName");
            Assert.Throws<ArgumentNullException>(() => new CommandStartedEvent("ping", null, databaseNamespace, 3, 4, connectionId)).ParamName.Should().Be("command");
            Assert.Throws<ArgumentNullException>(() => new CommandStartedEvent("ping", command, null, 3, 4, connectionId, serviceId)).ParamName.Should().Be("databaseNamespace");
            Assert.Throws<ArgumentNullException>(() => new CommandStartedEvent("ping", command, databaseNamespace, 3, 4, null, serviceId)).ParamName.Should().Be("connectionId");
            Assert.Throws<ArgumentNullException>(() => new CommandSucceededEvent(null, reply, databaseNamespace, 3, 4, connectionId, TimeSpan.Zero)).ParamName.Should().Be("commandName");
            Assert.Throws<ArgumentNullException>(() => new CommandSucceededEvent("ping", null, databaseNamespace, 3, 4, connectionId, TimeSpan.Zero)).ParamName.Should().Be("reply");
            Assert.Throws<ArgumentNullException>(() => new CommandSucceededEvent("ping", reply, null, 3, 4, connectionId, serviceId, TimeSpan.Zero)).ParamName.Should().Be("databaseNamespace");
            Assert.Throws<ArgumentNullException>(() => new CommandSucceededEvent("ping", reply, databaseNamespace, 3, 4, null, serviceId, TimeSpan.Zero)).ParamName.Should().Be("connectionId");
            Assert.Throws<ArgumentNullException>(() => new CommandFailedEvent(null, databaseNamespace, exception, 3, 4, connectionId, TimeSpan.Zero)).ParamName.Should().Be("commandName");
            Assert.Throws<ArgumentNullException>(() => new CommandFailedEvent("ping", null, exception, 3, 4, connectionId, TimeSpan.Zero)).ParamName.Should().Be("databaseNamespace");
            Assert.Throws<ArgumentNullException>(() => new CommandFailedEvent("ping", databaseNamespace, null, 3, 4, connectionId, serviceId, TimeSpan.Zero)).ParamName.Should().Be("exception");
            Assert.Throws<ArgumentNullException>(() => new CommandFailedEvent("ping", databaseNamespace, exception, 3, 4, null, serviceId, TimeSpan.Zero)).ParamName.Should().Be("connectionId");
        }

        [Fact]
        public void Cluster_events_should_expose_their_constructor_arguments()
        {
            var clusterId = new ClusterId(1);
            var endPoint = new DnsEndPoint("localhost", 27017);
            var serverId = new ServerId(clusterId, endPoint);
            var settings = new ClusterSettings();
            var oldDescription = ClusterDescription.CreateInitial(clusterId, directConnection: false);
            var newDescription = ClusterDescription.CreateInitial(clusterId, directConnection: true);

            var opening = new ClusterOpeningEvent(clusterId, settings);
            opening.ClusterId.Should().BeSameAs(clusterId);
            opening.ClusterSettings.Should().BeSameAs(settings);
            opening.ToString().Should().NotBeNull();
            new ClusterOpenedEvent(clusterId, settings, TimeSpan.FromSeconds(1)).Duration.Should().Be(TimeSpan.FromSeconds(1));
            new ClusterClosingEvent(clusterId).ClusterId.Should().BeSameAs(clusterId);
            new ClusterClosedEvent(clusterId, TimeSpan.Zero).ClusterId.Should().BeSameAs(clusterId);
            new ClusterAddingServerEvent(clusterId, endPoint).EndPoint.Should().BeSameAs(endPoint);
            new ClusterAddedServerEvent(serverId, TimeSpan.Zero).ClusterId.Should().BeSameAs(clusterId);

            var removing = new ClusterRemovingServerEvent(serverId, "Removing server.");
            removing.Reason.Should().Be("Removing server.");
            removing.ServerId.Should().BeSameAs(serverId);
            new ClusterRemovedServerEvent(serverId, "Server removed.", TimeSpan.Zero).Reason.Should().Be("Server removed.");

            var changed = new ClusterDescriptionChangedEvent(oldDescription, newDescription);
            changed.OldDescription.Should().BeSameAs(oldDescription);
            changed.NewDescription.Should().BeSameAs(newDescription);
            changed.ClusterId.Should().BeSameAs(clusterId);

            // unguarded (unchanged): null is stored, and the derived ids throw NullReferenceException
            var unguarded = new ClusterAddedServerEvent(null, TimeSpan.Zero);
            unguarded.ServerId.Should().BeNull();
            Assert.Throws<NullReferenceException>(() => unguarded.ClusterId);
            Assert.Throws<NullReferenceException>(() => new ClusterDescriptionChangedEvent(oldDescription, null).ClusterId);
        }

        [Fact]
        public void Server_selection_events_should_accept_a_null_operation_name()
        {
            var clusterId = new ClusterId(1);
            var serverId = new ServerId(clusterId, new DnsEndPoint("localhost", 27017));
            var clusterDescription = ClusterDescription.CreateInitial(clusterId, directConnection: false);
            var selector = WritableServerSelector.Instance;
            var selected = new ServerDescription(serverId, serverId.EndPoint);
            var exception = new TimeoutException();

            var selecting = new ClusterSelectingServerEvent(clusterDescription, selector, 3, "find");
            selecting.ClusterDescription.Should().BeSameAs(clusterDescription);
            selecting.ClusterId.Should().BeSameAs(clusterId);
            selecting.ServerSelector.Should().BeSameAs(selector);
            selecting.OperationId.Should().Be(3);
            selecting.OperationName.Should().Be("find");

            var selectedEvent = new ClusterSelectedServerEvent(clusterDescription, selector, selected, TimeSpan.FromSeconds(1), 3, "find");
            selectedEvent.SelectedServer.Should().BeSameAs(selected);
            selectedEvent.Duration.Should().Be(TimeSpan.FromSeconds(1));

            var failed = new ClusterSelectingServerFailedEvent(clusterDescription, selector, exception, 3, "find");
            failed.Exception.Should().BeSameAs(exception);

            // outside an operation scope EventContext.OperationName (and OperationId) is null: the events store null
            new ClusterSelectingServerEvent(clusterDescription, selector, null, null).OperationName.Should().BeNull();
            new ClusterSelectedServerEvent(clusterDescription, selector, selected, TimeSpan.Zero, null, null).OperationName.Should().BeNull();
            var failedWithoutOperation = new ClusterSelectingServerFailedEvent(clusterDescription, selector, exception, null, null);
            failedWithoutOperation.OperationName.Should().BeNull();
            failedWithoutOperation.OperationId.Should().NotHaveValue();
        }

        [Fact]
        public void Server_events_should_expose_their_constructor_arguments()
        {
            var clusterId = new ClusterId(1);
            var serverId = new ServerId(clusterId, new DnsEndPoint("localhost", 27017));
            var connectionId = new ConnectionId(serverId, 2);
            var settings = new ServerSettings();
            var oldDescription = new ServerDescription(serverId, serverId.EndPoint);
            var newDescription = new ServerDescription(serverId, serverId.EndPoint, reasonChanged: "changed");
            var reply = new BsonDocument("ok", 1);
            var exception = new IOException();

            new ServerOpeningEvent(serverId, settings).ServerSettings.Should().BeSameAs(settings);
            new ServerOpenedEvent(serverId, settings, TimeSpan.FromSeconds(1)).ClusterId.Should().BeSameAs(clusterId);
            new ServerClosingEvent(serverId).ServerId.Should().BeSameAs(serverId);
            new ServerClosedEvent(serverId, TimeSpan.Zero).ServerId.Should().BeSameAs(serverId);

            var changed = new ServerDescriptionChangedEvent(oldDescription, newDescription);
            changed.OldDescription.Should().BeSameAs(oldDescription);
            changed.NewDescription.Should().BeSameAs(newDescription);
            changed.ServerId.Should().BeSameAs(serverId);
            changed.ClusterId.Should().BeSameAs(clusterId);

            var started = new ServerHeartbeatStartedEvent(connectionId, awaited: true);
            started.ConnectionId.Should().BeSameAs(connectionId);
            started.ServerId.Should().BeSameAs(serverId);
            started.Awaited.Should().BeTrue();

            var failed = new ServerHeartbeatFailedEvent(connectionId, TimeSpan.Zero, exception, awaited: false);
            failed.Exception.Should().BeSameAs(exception);
            failed.ClusterId.Should().BeSameAs(clusterId);

            // the reply is optional: the 3-argument constructor stores null
            var succeeded = new ServerHeartbeatSucceededEvent(connectionId, TimeSpan.FromSeconds(1), false, reply);
            succeeded.Reply.Should().BeSameAs(reply);
            succeeded.Duration.Should().Be(TimeSpan.FromSeconds(1));
            new ServerHeartbeatSucceededEvent(connectionId, TimeSpan.Zero, true).Reply.Should().BeNull();
            new ServerHeartbeatSucceededEvent(connectionId, TimeSpan.Zero, true, null).Reply.Should().BeNull();
        }

        [Fact]
        public void SdamInformationEvent_should_format_nullable_arguments_and_guard_the_format()
        {
            var arg0Constructor = Constructor(typeof(SdamInformationEvent), typeof(string), typeof(object));
            Param(arg0Constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(arg0Constructor, 1).WriteState.Should().Be(NullabilityState.Nullable);
            var argsConstructor = Constructor(typeof(SdamInformationEvent), typeof(string), typeof(object[]));
            Param(argsConstructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(argsConstructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(argsConstructor, 1).ElementType.WriteState.Should().Be(NullabilityState.Nullable);
            Property(typeof(SdamInformationEvent), nameof(SdamInformationEvent.Message)).ReadState.Should().Be(NullabilityState.NotNull);

            new SdamInformationEvent("a {0} b", (object)"x").Message.Should().Be("a x b");
            new SdamInformationEvent("a {0} b", (object)null).Message.Should().Be("a  b");
            new SdamInformationEvent("{0}-{1}-{2}", 1, null, "z").Message.Should().Be("1--z");
            var @event = new SdamInformationEvent("m {0}", (object)1);
            @event.ToString().Should().Contain("m 1");
            @event.Message.Should().BeSameAs(@event.Message);

            Assert.Throws<ArgumentNullException>(() => new SdamInformationEvent(null, (object)1)).ParamName.Should().Be("messageFormat");
            Assert.Throws<ArgumentNullException>(() => new SdamInformationEvent(null, 1, 2)).ParamName.Should().Be("messageFormat");

            // a null args array (oblivious callers only) is stored and throws from string.Format when Message is read (unchanged)
            var nullArgs = new SdamInformationEvent("x", (object[])null);
            Assert.Throws<ArgumentNullException>(() => nullArgs.Message);
        }

        private static readonly Type[] __eventSubscriberTypes =
        {
            typeof(IEventSubscriber),
            typeof(SingleEventSubscriber<ClusterOpeningEvent>),
            typeof(ReflectionEventSubscriber),
            typeof(MongoDB.Driver.Core.Events.Diagnostics.TraceSourceCommandEventSubscriber),
            typeof(MongoDB.Driver.Core.Events.Diagnostics.TraceSourceEventSubscriber),
            typeof(MongoDB.Driver.Core.Events.Diagnostics.TraceSourceSdamEventSubscriber)
        };

        [Fact]
        public void Event_subscribers_should_have_the_expected_public_types_and_TryGetEventHandler_shape()
        {
            // PerformanceCounterEventSubscriber is compiled for net472 only
            var actual = typeof(IEventSubscriber).Assembly.GetExportedTypes()
                .Where(t => typeof(IEventSubscriber).IsAssignableFrom(t) || (t.IsGenericTypeDefinition && t.GetInterfaces().Contains(typeof(IEventSubscriber))))
                .Select(t => t.IsGenericTypeDefinition ? t.MakeGenericType(typeof(ClusterOpeningEvent)) : t);
            actual.Should().BeEquivalentTo(__eventSubscriberTypes);

            foreach (var type in __eventSubscriberTypes)
            {
                var method = type.GetMethod(nameof(IEventSubscriber.TryGetEventHandler));
                method.Should().NotBeNull(type.Name);
                var handler = method.GetParameters().Single();
                handler.IsOut.Should().BeTrue();
                __context.Create(handler).ReadState.Should().Be(NullabilityState.Nullable, type.Name);
                Attribute<NotNullWhenAttribute>(handler).ReturnValue.Should().BeTrue();
            }

            Param(Constructor(typeof(SingleEventSubscriber<ClusterOpeningEvent>), typeof(Action<ClusterOpeningEvent>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var reflectionConstructor = Constructor(typeof(ReflectionEventSubscriber), typeof(object), typeof(string), typeof(BindingFlags));
            Param(reflectionConstructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(reflectionConstructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var type in __eventSubscriberTypes.Where(t => t.Name.StartsWith("TraceSource")))
            {
                Param(Constructor(type, typeof(TraceSource)), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }
        }

        private sealed class ReflectionHandlers
        {
            public readonly List<object> Received = new List<object>();

            public void Handle(ClusterOpeningEvent @event) => Received.Add(@event);

            public void Handle(CommandStartedEvent @event) => Received.Add(@event);

            public void On(ServerClosingEvent @event) => Received.Add(@event);

            public int Handle(ServerOpeningEvent @event) => 0; // not void: ignored
        }

        [Fact]
        public void SingleEventSubscriber_and_ReflectionEventSubscriber_should_dispatch_in_memory()
        {
            var clusterId = new ClusterId(1);
            var opening = new ClusterOpeningEvent(clusterId, new ClusterSettings());

            ClusterOpeningEvent? received = null;
            Action<ClusterOpeningEvent> action = e => received = e;
            var single = new SingleEventSubscriber<ClusterOpeningEvent>(action);
            single.TryGetEventHandler<ClusterOpeningEvent>(out var openingHandler).Should().BeTrue();
            openingHandler.Should().BeSameAs(action);
            openingHandler(opening);
            received.Should().Be(opening);
            single.TryGetEventHandler<ClusterClosingEvent>(out var closingHandler).Should().BeFalse();
            closingHandler.Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => new SingleEventSubscriber<ClusterOpeningEvent>(null)).ParamName.Should().Be("handler");

            var handlers = new ReflectionHandlers();
            var reflection = new ReflectionEventSubscriber(handlers);
            reflection.TryGetEventHandler<ClusterOpeningEvent>(out var reflectedOpening).Should().BeTrue();
            reflectedOpening(opening);
            handlers.Received.Should().Equal(opening);
            reflection.TryGetEventHandler<CommandStartedEvent>(out var reflectedStarted).Should().BeTrue();
            reflectedStarted.Should().NotBeNull();
            reflection.TryGetEventHandler<ClusterClosingEvent>(out var reflectedClosing).Should().BeFalse();
            reflectedClosing.Should().BeNull();
            reflection.TryGetEventHandler<ServerOpeningEvent>(out var nonVoid).Should().BeFalse();
            nonVoid.Should().BeNull();

            var custom = new ReflectionEventSubscriber(handlers, "On");
            custom.TryGetEventHandler<ServerClosingEvent>(out var onClosing).Should().BeTrue();
            onClosing.Should().NotBeNull();
            custom.TryGetEventHandler<ClusterOpeningEvent>(out var notOn).Should().BeFalse();
            notOn.Should().BeNull();
            new ReflectionEventSubscriber(handlers, bindingFlags: BindingFlags.Instance | BindingFlags.NonPublic)
                .TryGetEventHandler<ClusterOpeningEvent>(out var nonPublic).Should().BeFalse();
            nonPublic.Should().BeNull();

            Assert.Throws<ArgumentNullException>(() => new ReflectionEventSubscriber(null)).ParamName.Should().Be("instance");
            Assert.Throws<ArgumentNullException>(() => new ReflectionEventSubscriber(handlers, null)).ParamName.Should().Be("methodName");
            Assert.Throws<ArgumentException>(() => new ReflectionEventSubscriber(handlers, "")).ParamName.Should().Be("methodName");
        }

        private sealed class RecordingTraceListener : TraceListener
        {
            public readonly System.Text.StringBuilder Output = new System.Text.StringBuilder();

            public override void Write(string message) => Output.Append(message);

            public override void WriteLine(string message) => Output.AppendLine(message);
        }

        [Fact]
        public void TraceSource_subscribers_should_guard_and_dispatch_to_a_private_trace_source()
        {
            var serverId = new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017));
            var connectionId = new ConnectionId(serverId, 2);
            var started = new CommandStartedEvent("ping", new BsonDocument("ping", 1), new DatabaseNamespace("db"), 3, 4, connectionId);
            var heartbeat = new ServerHeartbeatSucceededEvent(connectionId, TimeSpan.Zero, false);

            Assert.Throws<ArgumentNullException>(() => new MongoDB.Driver.Core.Events.Diagnostics.TraceSourceCommandEventSubscriber(null)).ParamName.Should().Be("traceSource");
            Assert.Throws<ArgumentNullException>(() => new MongoDB.Driver.Core.Events.Diagnostics.TraceSourceEventSubscriber(null)).ParamName.Should().Be("traceSource");
            Assert.Throws<ArgumentNullException>(() => new MongoDB.Driver.Core.Events.Diagnostics.TraceSourceSdamEventSubscriber(null)).ParamName.Should().Be("traceSource");

            var traceSource = new TraceSource(nameof(TraceSource_subscribers_should_guard_and_dispatch_to_a_private_trace_source), SourceLevels.All);
            var listener = new RecordingTraceListener();
            traceSource.Listeners.Clear();
            traceSource.Listeners.Add(listener);
            try
            {
                var command = new MongoDB.Driver.Core.Events.Diagnostics.TraceSourceCommandEventSubscriber(traceSource);
                command.TryGetEventHandler<CommandStartedEvent>(out var startedHandler).Should().BeTrue();
                startedHandler(started);
                listener.Output.ToString().Should().Contain("sending { \"ping\" : 1 }");
                command.TryGetEventHandler<ServerHeartbeatSucceededEvent>(out var notCommand).Should().BeFalse();
                notCommand.Should().BeNull();

                var sdam = new MongoDB.Driver.Core.Events.Diagnostics.TraceSourceSdamEventSubscriber(traceSource);
                sdam.TryGetEventHandler<ServerHeartbeatSucceededEvent>(out var heartbeatHandler).Should().BeTrue();
                heartbeatHandler(heartbeat); // the reply is null here and is not traced
                listener.Output.ToString().Should().Contain("sent heartbeat");
                sdam.TryGetEventHandler<CommandStartedEvent>(out var notSdam).Should().BeFalse();
                notSdam.Should().BeNull();

                var all = new MongoDB.Driver.Core.Events.Diagnostics.TraceSourceEventSubscriber(traceSource);
                all.TryGetEventHandler<SdamInformationEvent>(out var informationHandler).Should().BeTrue();
                informationHandler(new SdamInformationEvent("info {0}", (object)null));
                listener.Output.ToString().Should().Contain("info ");
                all.TryGetEventHandler<CommandStartedEvent>(out var notAll).Should().BeFalse();
                notAll.Should().BeNull();
            }
            finally
            {
                traceSource.Listeners.Clear();
                traceSource.Close();
            }
        }
    }
}
#endif
