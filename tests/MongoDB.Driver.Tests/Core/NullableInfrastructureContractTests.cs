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
using System.Diagnostics.CodeAnalysis;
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
using MongoDB.Driver.Core.Misc;
using Xunit;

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
    }
}
#endif
