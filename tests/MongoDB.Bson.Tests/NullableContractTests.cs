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
        public void BsonValue_reference_type_conversions_should_be_NotNullIfNotNull_value()
        {
            var operators = typeof(BsonValue).GetMethods().Where(m => m.Name == "op_Implicit" || m.Name == "op_Explicit").ToArray();
            var cases = new (string Name, Type From, Type To)[]
            {
                ("op_Implicit", typeof(byte[]), typeof(BsonValue)),
                ("op_Implicit", typeof(System.Text.RegularExpressions.Regex), typeof(BsonValue)),
                ("op_Implicit", typeof(string), typeof(BsonValue)),
                ("op_Explicit", typeof(BsonValue), typeof(byte[])),
                ("op_Explicit", typeof(BsonValue), typeof(System.Text.RegularExpressions.Regex)),
                ("op_Explicit", typeof(BsonValue), typeof(string))
            };

            foreach (var (name, from, to) in cases)
            {
                var method = operators.Single(m => m.Name == name && m.ReturnType == to && m.GetParameters()[0].ParameterType == from);
                var attribute = method.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>();
                attribute.Should().NotBeNull($"{from.Name} -> {to.Name}");
                attribute.ParameterName.Should().Be("value", $"{from.Name} -> {to.Name}");
            }
        }

        [Fact]
        public void BsonValue_reference_type_conversions_should_return_null_only_for_null_input()
        {
            ((BsonValue)(byte[])null).Should().BeNull();
            ((BsonValue)(System.Text.RegularExpressions.Regex)null).Should().BeNull();
            ((BsonValue)(string)null).Should().BeNull();
            ((byte[])(BsonValue)null).Should().BeNull();
            ((System.Text.RegularExpressions.Regex)(BsonValue)null).Should().BeNull();
            ((string)(BsonValue)null).Should().BeNull();

            ((BsonValue)new byte[] { 1 }).Should().NotBeNull();
            ((BsonValue)new System.Text.RegularExpressions.Regex("a")).Should().NotBeNull();
            ((BsonValue)"a").Should().NotBeNull();
            ((byte[])(BsonValue)new byte[] { 1 }).Should().NotBeNull();
            ((System.Text.RegularExpressions.Regex)(BsonValue)new System.Text.RegularExpressions.Regex("a")).Should().NotBeNull();
            ((string)(BsonValue)"a").Should().NotBeNull();
        }

        [Fact]
        public void BsonException_format_constructor_should_accept_null_args()
        {
            var ctor = typeof(BsonException).GetConstructor(new[] { typeof(string), typeof(object[]) });
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var info = Param(ctor, 1);
            info.ElementType.Should().NotBeNull();
            info.ElementType.WriteState.Should().Be(NullabilityState.Nullable);

            new BsonException("a{0}b", (object)null).Message.Should().Be("ab");
        }

        [Fact]
        public void BsonUtils_TryParseHexString_input_should_be_NotNullWhen_true()
        {
            var method = typeof(BsonUtils).GetMethod("TryParseHexString", new[] { typeof(string), typeof(byte[]).MakeByRefType() });
            var attribute = method.GetParameters()[0].GetCustomAttribute<NotNullWhenAttribute>();
            attribute.Should().NotBeNull();
            attribute.ReturnValue.Should().BeTrue();
            BsonUtils.TryParseHexString(null, out _).Should().BeFalse();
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
        [Fact]
        public void BsonDocument_Add_name_and_value_should_require_non_null()
        {
            var method = typeof(BsonDocument).GetMethod("Add", new[] { typeof(string), typeof(BsonValue) });
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => new BsonDocument().Add("a", (BsonValue)null);
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonDocument_Add_with_condition_should_allow_null_value_when_condition_is_false()
        {
            var method = typeof(BsonDocument).GetMethod("Add", new[] { typeof(string), typeof(BsonValue), typeof(bool) });
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).WriteState.Should().Be(NullabilityState.Nullable);
            new BsonDocument().Add("a", (BsonValue)null, false).ElementCount.Should().Be(0);
            Action act = () => new BsonDocument().Add("a", (BsonValue)null, true);
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonDocument_indexer_set_should_require_non_null_value()
        {
            var setter = typeof(BsonDocument).GetProperty("Item", new[] { typeof(string) }).SetMethod;
            Param(setter, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => { new BsonDocument()["a"] = null; };
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonDocument_TryGetValue_should_be_NotNullWhen_true_on_out_parameter()
        {
            var parameter = typeof(BsonDocument).GetMethod("TryGetValue").GetParameters()[1];
            parameter.GetCustomAttribute<NotNullWhenAttribute>().Should().NotBeNull();
            __context.Create(parameter).ReadState.Should().Be(NullabilityState.Nullable);
            new BsonDocument().TryGetValue("a", out var value).Should().BeFalse();
            value.Should().BeNull();
        }

        [Fact]
        public void BsonDocument_TryParse_should_accept_null_string()
        {
            var method = typeof(BsonDocument).GetMethod("TryParse");
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            method.GetParameters()[0].GetCustomAttribute<NotNullWhenAttribute>().Should().NotBeNull();
            method.GetParameters()[1].GetCustomAttribute<NotNullWhenAttribute>().Should().NotBeNull();
            BsonDocument.TryParse(null, out _).Should().BeFalse();
        }

        [Fact]
        public void BsonDocument_Parse_should_require_non_null_json()
        {
            Param(typeof(BsonDocument).GetMethod("Parse"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => BsonDocument.Parse(null);
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonDocument_GetValue_with_default_should_accept_and_return_null_default()
        {
            var method = typeof(BsonDocument).GetMethod("GetValue", new[] { typeof(string), typeof(BsonValue) });
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
            new BsonDocument().GetValue("a", null).Should().BeNull();
        }

        [Fact]
        public void BsonDocument_equality_and_Equals_should_accept_null()
        {
            var op = typeof(BsonDocument).GetMethod("op_Equality", new[] { typeof(BsonDocument), typeof(BsonDocument) });
            Param(op, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(op, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonDocument).GetMethod("Equals", new[] { typeof(BsonDocument) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonDocument).GetMethod("Equals", new[] { typeof(object) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonDocument).GetMethod("CompareTo", new[] { typeof(BsonDocument) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            (new BsonDocument() == null).Should().BeFalse();
            new BsonDocument().CompareTo((BsonDocument)null).Should().Be(1);
        }

        [Fact]
        public void BsonDocument_Merge_and_ContainsValue_should_require_non_null()
        {
            Param(typeof(BsonDocument).GetMethod("Merge", new[] { typeof(BsonDocument) }), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(typeof(BsonDocument).GetMethod("ContainsValue"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action merge = () => new BsonDocument().Merge(null);
            Assert.Throws<ArgumentNullException>(merge);
            Action contains = () => new BsonDocument().ContainsValue(null);
            Assert.Throws<ArgumentNullException>(contains);
        }

        [Fact]
        public void BsonDocument_dictionary_values_should_be_nullable()
        {
            var ctor = typeof(BsonDocument).GetConstructor(new[] { typeof(Dictionary<string, object>) });
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 0).GenericTypeArguments[1].WriteState.Should().Be(NullabilityState.Nullable);
            Return(typeof(BsonDocument).GetMethod("ToDictionary")).GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable);
            new BsonDocument(new Dictionary<string, object> { { "a", null } })["a"].Should().Be(BsonNull.Value);
        }

        [Fact]
        public void BsonArray_Add_should_require_non_null_value()
        {
            Param(typeof(BsonArray).GetMethod("Add", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => new BsonArray().Add((BsonValue)null);
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonArray_Contains_should_accept_null_but_IndexOf_should_not()
        {
            Param(typeof(BsonArray).GetMethod("Contains"), 0).WriteState.Should().Be(NullabilityState.Nullable);
            new BsonArray().Contains(null).Should().BeFalse();
            Param(typeof(BsonArray).GetMethod("IndexOf", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Action act = () => new BsonArray().IndexOf(null);
            Assert.Throws<ArgumentNullException>(act);
        }

        [Fact]
        public void BsonArray_string_range_should_allow_null_elements()
        {
            var method = typeof(BsonArray).GetMethod("AddRange", new[] { typeof(IEnumerable<string>) });
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable);
            new BsonArray().AddRange(new string[] { null })[0].Should().Be(BsonNull.Value);
        }

        [Fact]
        public void BsonDocumentWrapper_should_require_serializer_but_allow_null_wrapped()
        {
            var ctor = typeof(BsonDocumentWrapper).GetConstructor(new[] { typeof(object), typeof(MongoDB.Bson.Serialization.IBsonSerializer) });
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            __context.Create(typeof(BsonDocumentWrapper).GetProperty("Wrapped")).ReadState.Should().Be(NullabilityState.Nullable);
            Action act = () => new BsonDocumentWrapper(new object(), null);
            Assert.Throws<ArgumentNullException>(act);
            new BsonDocumentWrapper(null).Wrapped.Should().BeNull();
        }

        [Fact]
        public void BsonDocument_GetValue_with_default_should_return_non_null_when_default_is_non_null()
        {
            foreach (var type in new[] { typeof(BsonDocument), typeof(RawBsonDocument), typeof(LazyBsonDocument) })
            {
                var method = type.GetMethod("GetValue", new[] { typeof(string), typeof(BsonValue) });
                var attribute = method.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>();
                attribute.Should().NotBeNull(type.Name);
                attribute.ParameterName.Should().Be("defaultValue");
            }

            var bytes = new BsonDocument("a", 1).ToBson();
            BsonDocument[] documents = { new BsonDocument("a", 1), new RawBsonDocument(bytes), new LazyBsonDocument(bytes) };
            foreach (var document in documents)
            {
                document.GetValue("missing", BsonBoolean.True).Should().BeSameAs(BsonBoolean.True);
                document.GetValue("missing", null).Should().BeNull();
                document.GetValue("a", null).Should().Be(1);
            }
        }

        [Fact]
        public void Raw_and_lazy_constructors_should_require_non_null_slice_and_bytes()
        {
            foreach (var type in new[] { typeof(RawBsonDocument), typeof(RawBsonArray), typeof(LazyBsonDocument), typeof(LazyBsonArray) })
            {
                var argumentTypes = type.Name.EndsWith("Array") ? new[] { typeof(MongoDB.Bson.IO.IByteBuffer) } : new[] { typeof(MongoDB.Bson.IO.IByteBuffer), typeof(byte[]) };
                foreach (var argumentType in argumentTypes)
                {
                    var ctor = type.GetConstructor(new[] { argumentType });
                    Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name + " " + argumentType.Name);
                    Action act = () => ctor.Invoke(new object[] { null });
                    var exception = Assert.Throws<TargetInvocationException>(act);
                    exception.InnerException.Should().BeOfType<ArgumentNullException>();
                }
            }
        }

        [Fact]
        public void Slice_should_be_nullable_only_where_it_can_be_null_after_dispose_or_materialization()
        {
            __context.Create(typeof(RawBsonDocument).GetProperty("Slice")).ReadState.Should().Be(NullabilityState.NotNull);
            __context.Create(typeof(RawBsonArray).GetProperty("Slice")).ReadState.Should().Be(NullabilityState.Nullable);
            __context.Create(typeof(LazyBsonDocument).GetProperty("Slice")).ReadState.Should().Be(NullabilityState.Nullable);
            __context.Create(typeof(LazyBsonArray).GetProperty("Slice")).ReadState.Should().Be(NullabilityState.Nullable);

            var bytes = new BsonDocument("a", 1).ToBson();
            var raw = new RawBsonArray(new MongoDB.Bson.IO.ByteArrayBuffer(new byte[] { 12, 0, 0, 0, 16, 48, 0, 1, 0, 0, 0, 0 }, isReadOnly: true));
            raw.Slice.Should().NotBeNull();
            raw.Dispose();
            raw.Slice.Should().BeNull();

            var lazy = new LazyBsonDocument(bytes);
            lazy.Slice.Should().NotBeNull();
            lazy.ElementCount.Should().Be(1);
            lazy.Slice.Should().BeNull();
        }

        [Fact]
        public void BsonTypeMapper_MapToDotNetValue_should_return_nullable_because_BsonNull_maps_to_null()
        {
            var method = typeof(BsonTypeMapper).GetMethods().First(m => m.Name == "MapToDotNetValue" && m.GetParameters().Length == 1);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            BsonTypeMapper.MapToDotNetValue(BsonNull.Value).Should().BeNull();
            BsonTypeMapper.MapToDotNetValue(new BsonInt32(1)).Should().Be(1);
        }

        [Fact]
        public void BsonTypeMapper_MapToBsonValue_should_accept_null_and_return_non_null()
        {
            foreach (var method in typeof(BsonTypeMapper).GetMethods().Where(m => m.Name == "MapToBsonValue"))
            {
                Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            }
            BsonTypeMapper.MapToBsonValue(null).Should().BeSameAs(BsonNull.Value);
            BsonTypeMapper.MapToBsonValue(null, BsonType.Null).Should().BeSameAs(BsonNull.Value);
        }

        [Fact]
        public void BsonTypeMapper_TryMapToBsonValue_should_have_NotNullWhen_true_out_parameter()
        {
            var method = typeof(BsonTypeMapper).GetMethod("TryMapToBsonValue");
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            var parameter = method.GetParameters()[1];
            __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            parameter.GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();

            BsonTypeMapper.TryMapToBsonValue(null, out var nullMapped).Should().BeTrue();
            nullMapped.Should().BeSameAs(BsonNull.Value);
            BsonTypeMapper.TryMapToBsonValue(new object(), out var unmapped).Should().BeFalse();
            unmapped.Should().BeNull();
        }

        [Fact]
        public void BsonUtils_TryParseHexString_should_have_nullable_input_and_NotNullWhen_true_out_parameter()
        {
            var method = typeof(BsonUtils).GetMethod("TryParseHexString", new[] { typeof(string), typeof(byte[]).MakeByRefType() });
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            var parameter = method.GetParameters()[1];
            __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            parameter.GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();

            BsonUtils.TryParseHexString(null, out var bytes).Should().BeFalse();
            bytes.Should().BeNull();
            BsonUtils.TryParseHexString("0aff", out bytes).Should().BeTrue();
            bytes.Should().Equal(0x0a, 0xff);
        }

        [Fact]
        public void BsonExtensionMethods_should_tolerate_null_objects()
        {
            var toBsonDocument = typeof(BsonExtensionMethods).GetMethods()
                .Where(m => m.Name == "ToBsonDocument" && m.IsPublic && !m.IsGenericMethodDefinition).Single();
            Param(toBsonDocument, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(toBsonDocument).ReadState.Should().Be(NullabilityState.Nullable);
            ((object)null).ToBsonDocument(typeof(object)).Should().BeNull();

            var toJson = typeof(BsonExtensionMethods).GetMethods().Where(m => m.Name == "ToJson" && !m.IsGenericMethodDefinition).Single();
            Param(toJson, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(toJson, 2).WriteState.Should().Be(NullabilityState.Nullable);
            ((object)null).ToJson(typeof(object)).Should().Be("null");

            var toBson = typeof(BsonExtensionMethods).GetMethods().Where(m => m.Name == "ToBson" && !m.IsGenericMethodDefinition).Single();
            Param(toBson, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(toBson, 2).WriteState.Should().Be(NullabilityState.Nullable);
            Return(toBson).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Exception_constructors_should_follow_BCL_nullability_and_accept_null()
        {
            foreach (var type in new[] { typeof(BsonException), typeof(BsonInternalException), typeof(BsonSerializationException), typeof(TruncationException), typeof(DuplicateBsonMemberMapAttributeException) })
            {
                var ctor = type.GetConstructor(new[] { typeof(string), typeof(Exception) });
                Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable, type.Name);
                Param(ctor, 1).WriteState.Should().Be(NullabilityState.Nullable, type.Name);
                var exception = (Exception)ctor.Invoke(new object[] { null, null });
                exception.InnerException.Should().BeNull();
            }
        }

        [Fact]
        public void BsonDefaults_dynamic_serializers_should_be_nullable_because_they_can_be_set_to_null()
        {
            foreach (var name in new[] { "DynamicArraySerializer", "DynamicDocumentSerializer" })
            {
                __context.Create(typeof(BsonDefaults).GetProperty(name)).ReadState.Should().Be(NullabilityState.Nullable);
                __context.Create(typeof(BsonDefaults).GetProperty(name)).WriteState.Should().Be(NullabilityState.Nullable);
            }

            var registry = new BsonDefaultsRegistry(MongoDB.Bson.Serialization.BsonSerializationDomain.Default);
            registry.DynamicArraySerializer.Should().NotBeNull();
            registry.DynamicArraySerializer = null;
            registry.DynamicArraySerializer.Should().BeNull();
        }

        [Fact]
        public void BsonExtensionMethods_ToBsonDocument_should_return_non_null_when_obj_is_non_null()
        {
            var methods = typeof(BsonExtensionMethods).GetMethods().Where(m => m.Name == "ToBsonDocument" && m.IsPublic).ToList();
            methods.Should().HaveCount(2);
            foreach (var method in methods)
            {
                var attribute = method.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>();
                attribute.Should().NotBeNull(method.ToString());
                attribute.ParameterName.Should().Be("obj");
            }

            ((object)null).ToBsonDocument(typeof(object)).Should().BeNull();
            new BsonDocument("a", 1).ToBsonDocument(typeof(BsonDocument)).Should().NotBeNull();
            new { A = 1 }.ToBsonDocument(typeof(object)).Should().NotBeNull();
        }
    }
}
#endif
