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

#if NET6_0_OR_GREATER
using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
using Xunit;

namespace MongoDB.Bson.Tests
{
    // Contract tests for the nullable rollout: annotations that encode a deliberate decision must be visible to consumers through reflection (NullabilityInfoContext is not available on net472).
    public class NullableContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        [Fact]
        public void BsonNull_Equals_object_parameter_should_be_nullable()
        {
            var method = typeof(BsonNull).GetMethod("Equals", new[] { typeof(object) });

            var info = __context.Create(method.GetParameters()[0]);

            info.WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonNull_equality_operator_parameters_should_be_nullable()
        {
            var method = typeof(BsonNull).GetMethod("op_Equality", new[] { typeof(BsonNull), typeof(BsonNull) });

            foreach (var parameter in method.GetParameters())
            {
                __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            }
        }

        [Fact]
        public void ObjectId_TryParse_string_parameter_should_be_nullable_and_NotNullWhen_true()
        {
            var method = typeof(ObjectId).GetMethod("TryParse", new[] { typeof(string), typeof(ObjectId).MakeByRefType() });
            var parameter = method.GetParameters()[0];

            __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            parameter.GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();
        }

        [Fact]
        public void BsonValue_implicit_conversion_from_string_should_return_nullable_BsonValue()
        {
            var method = typeof(BsonValue).GetMethod("op_Implicit", new[] { typeof(string) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonValue_implicit_conversion_from_string_should_actually_return_null_for_null()
        {
            BsonValue result = (string)null;

            result.Should().BeNull();   // pins the behavior the annotation describes
        }

        [Fact]
        public void BsonValue_explicit_conversion_to_string_should_accept_and_return_null()
        {
            var method = typeof(BsonValue).GetMethods().Single(m => m.Name == "op_Explicit" && m.ReturnType == typeof(string));

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonValue_explicit_conversion_to_bool_should_require_non_null_argument()
        {
            var method = typeof(BsonValue).GetMethods().Single(m => m.Name == "op_Explicit" && m.ReturnType == typeof(bool));

            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void BsonValue_Create_should_accept_null_and_return_non_null()
        {
            var method = typeof(BsonValue).GetMethod("Create", new[] { typeof(object) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void BsonValue_equality_members_should_accept_null()
        {
            Param(typeof(BsonValue).GetMethod("CompareTo", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonValue).GetMethod("Equals", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonValue).GetMethod("Equals", new[] { typeof(object) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var lessThan = typeof(BsonValue).GetMethod("op_LessThan", new[] { typeof(BsonValue), typeof(BsonValue) });
            Param(lessThan, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(lessThan, 1).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonValue_OperatorEqualsImplementation_should_accept_null()
        {
            var method = typeof(BsonValue).GetMethod("OperatorEqualsImplementation", BindingFlags.NonPublic | BindingFlags.Instance);

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonInt32_equality_with_null_rhs_should_be_false_and_not_throw()
        {
            var result = new BsonInt32(1) == (BsonInt32)null;

            result.Should().BeFalse();
        }

        [Fact]
        public void BsonString_constructor_should_require_non_null_value()
        {
            var ctor = typeof(BsonString).GetConstructor(new[] { typeof(string) });

            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => new BsonString(null);
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonString_implicit_conversion_from_string_should_require_non_null_value()
        {
            var method = typeof(BsonString).GetMethod("op_Implicit", new[] { typeof(string) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            Action act = () => { BsonString _ = (string)null; };
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonBinaryData_constructor_should_require_non_null_bytes()
        {
            var ctor = typeof(BsonBinaryData).GetConstructor(new[] { typeof(byte[]) });

            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => new BsonBinaryData((byte[])null);
            Assert.Throws<ArgumentNullException>(act);
            Return(typeof(BsonBinaryData).GetProperty("Bytes").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void BsonElement_constructor_should_require_non_null_name_and_value()
        {
            var ctor = typeof(BsonElement).GetConstructor(new[] { typeof(string), typeof(BsonValue) });

            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Action nullName = () => new BsonElement(null, BsonNull.Value);
            Action nullValue = () => new BsonElement("a", null);
            Assert.Throws<ArgumentNullException>(nullName);
            Assert.Throws<ArgumentNullException>(nullValue);
        }

        [Fact]
        public void BsonElement_Equals_object_parameter_should_be_nullable()
        {
            var method = typeof(BsonElement).GetMethod("Equals", new[] { typeof(object) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            new BsonElement("a", 1).Equals(null).Should().BeFalse();
        }

        [Fact]
        public void BsonRegularExpression_constructor_should_require_non_null_pattern_but_accept_null_options()
        {
            var ctor = typeof(BsonRegularExpression).GetConstructor(new[] { typeof(string), typeof(string) });

            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Action nullPattern = () => new BsonRegularExpression(null, "i");
            Action nullOptions = () => new BsonRegularExpression("a", null);
            Assert.Throws<ArgumentNullException>(nullPattern);
            Record.Exception(nullOptions).Should().BeNull();
            Return(typeof(BsonRegularExpression).GetProperty("Options").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);
            new BsonRegularExpression("a", null).Options.Should().Be("");
        }

        [Fact]
        public void BsonJavaScriptWithScope_constructor_should_require_non_null_code_and_scope()
        {
            var ctor = typeof(BsonJavaScriptWithScope).GetConstructor(new[] { typeof(string), typeof(BsonDocument) });

            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => new BsonJavaScriptWithScope("x", null);
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonString_subclass_equality_members_should_accept_null()
        {
            Param(typeof(BsonString).GetMethod("CompareTo", new[] { typeof(BsonString) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonString).GetMethod("CompareTo", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonString).GetMethod("Equals", new[] { typeof(BsonString) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonString).GetMethod("Equals", new[] { typeof(object) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var equality = typeof(BsonString).GetMethod("op_Equality", new[] { typeof(BsonString), typeof(BsonString) });
            Param(equality, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(equality, 1).WriteState.Should().Be(NullabilityState.Nullable);
            new BsonString("a").CompareTo((BsonString)null).Should().Be(1);
            (new BsonString("a") == (BsonString)null).Should().BeFalse();
        }

        [Theory]
        [InlineData(typeof(BsonInt32))]
        [InlineData(typeof(BsonInt64))]
        [InlineData(typeof(BsonDouble))]
        [InlineData(typeof(BsonDecimal128))]
        public void Numeric_OperatorEqualsImplementation_override_should_accept_null(Type type)
        {
            var method = type.GetMethod("OperatorEqualsImplementation", BindingFlags.NonPublic | BindingFlags.Instance);

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonBoolean_IConvertible_implementation_provider_should_be_nullable()
        {
            var method = typeof(BsonBoolean).GetMethod("IConvertibleToInt32Implementation", BindingFlags.NonPublic | BindingFlags.Instance);

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Decimal128_TryParse_should_accept_null_string_and_be_NotNullWhen_true()
        {
            var method = typeof(Decimal128).GetMethod("TryParse", new[] { typeof(string), typeof(Decimal128).MakeByRefType() });
            var parameter = method.GetParameters()[0];

            __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            parameter.GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();
            Decimal128.TryParse(null, out _).Should().BeFalse();
        }

        [Fact]
        public void Decimal128_Parse_should_require_non_null_string()
        {
            var method = typeof(Decimal128).GetMethod("Parse", new[] { typeof(string) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => Decimal128.Parse(null);
            Assert.Throws<FormatException>(act);
        }

        [Fact]
        public void Decimal128_Equals_object_parameter_should_be_nullable()
        {
            var method = typeof(Decimal128).GetMethod("Equals", new[] { typeof(object) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Decimal128.Zero.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void GuidConverter_FromBytes_should_require_non_null_bytes()
        {
            var method = typeof(GuidConverter).GetMethod("FromBytes", new[] { typeof(byte[]), typeof(GuidRepresentation) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => GuidConverter.FromBytes(null, GuidRepresentation.Standard);
            Assert.Throws<NullReferenceException>(act);
        }

        [Fact]
        public void ICustomBsonTypeMapper_TryMapToBsonValue_should_have_NotNullWhen_true_on_out_parameter()
        {
            var method = typeof(ICustomBsonTypeMapper).GetMethod("TryMapToBsonValue");
            var parameter = method.GetParameters()[1];

            parameter.GetCustomAttribute<NotNullWhenAttribute>().Should().NotBeNull();
            __context.Create(parameter).ReadState.Should().Be(NullabilityState.Nullable);
        }
    }
}
#endif
