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
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Bson.Serialization.IdGenerators;
using MongoDB.Bson.Serialization.Options;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Bson.TestHelpers;
using Xunit;

namespace MongoDB.Bson.Tests.Serialization
{
    // Contract tests for the nullable rollout of Serialization/: annotations that encode a deliberate decision must be visible to consumers through reflection.
    // some of these tests resolve the shared List<object> serializer, so the fixture must replace the ObjectSerializer first
    [Collection(RegisterObjectSerializerFixture.CollectionName)]
    public class NullableSerializationContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
        }

        // true when the compiler emitted NullableAttribute(2) for the parameter's top-level type (i.e. it was written 'T?')
        private static bool IsAnnotatedNullable(ParameterInfo parameter)
        {
            var attribute = parameter.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            if (attribute == null)
            {
                return false;
            }

            var argument = attribute.ConstructorArguments[0];
            return argument.Value is byte b
                ? b == 2
                : (byte)((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).First().Value == 2;
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, parameterTypes);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        private static ConstructorInfo Constructor(Type type, params Type[] parameterTypes)
        {
            var ctor = type.GetConstructor(parameterTypes);
            ctor.Should().NotBeNull($"{type.Name} constructor should exist");
            return ctor;
        }

        private static T Attribute<T>(ParameterInfo parameter) where T : System.Attribute
        {
            var attribute = parameter.GetCustomAttribute<T>();
            attribute.Should().NotBeNull($"{parameter.Member.Name}.{parameter.Name} should have {typeof(T).Name}");
            return attribute;
        }

        public class ClassWithStringId
        {
            public string Id { get; set; }
            public int X { get; set; }
        }

        // ---- IBsonSerializer (untyped) ----

        [Fact]
        public void IBsonSerializer_untyped_Deserialize_and_Serialize_should_carry_null()
        {
            var deserialize = Method(typeof(IBsonSerializer), "Deserialize", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs));
            Return(deserialize).ReadState.Should().Be(NullabilityState.Nullable);
            Param(deserialize, 0).WriteState.Should().Be(NullabilityState.NotNull);

            var serialize = Method(typeof(IBsonSerializer), "Serialize", typeof(BsonSerializationContext), typeof(BsonSerializationArgs), typeof(object));
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 2).WriteState.Should().Be(NullabilityState.Nullable);

            Property(typeof(IBsonSerializer), "ValueType").ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: BSON null <-> null through the untyped interface
            IBsonSerializer serializer = StringSerializer.Instance;
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("x");
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = typeof(string) }, null);
                writer.WriteEndDocument();
            }
            document["x"].Should().Be(BsonNull.Value);

            using (var reader = new BsonDocumentReader(document))
            {
                reader.ReadStartDocument();
                reader.ReadName("x");
                serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader), new BsonDeserializationArgs { NominalType = typeof(string) }).Should().BeNull();
            }
        }

        [Fact]
        public void IBsonSerializer_generic_TValue_should_carry_its_own_nullability()
        {
            // TValue is not annotated with '?': the type argument decides (IBsonSerializer<string?> vs IBsonSerializer<string>).
            var openType = typeof(IBsonSerializer<>);
            var deserialize = openType.GetMethods().Single(m => m.Name == "Deserialize");
            var serialize = openType.GetMethods().Single(m => m.Name == "Serialize");
            // NullabilityInfoContext reports an unconstrained T as Nullable whether or not it carries '?', so check
            // that the members are annotated (not Unknown) and that no NullableAttribute(2) ('T?') was emitted.
            Return(deserialize).ReadState.Should().NotBe(NullabilityState.Unknown);
            Param(serialize, 2).WriteState.Should().NotBe(NullabilityState.Unknown);
            IsAnnotatedNullable(deserialize.ReturnParameter).Should().BeFalse();
            IsAnnotatedNullable(serialize.GetParameters()[2]).Should().BeFalse();
            Param(deserialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: a reference-type serializer round-trips null through the generic interface
            IBsonSerializer<string> serializer = StringSerializer.Instance;
            serializer.ToBsonValue(null).Should().Be(BsonNull.Value);
        }

        // ---- IBsonSerializerExtensions ----

        [Fact]
        public void IBsonSerializerExtensions_untyped_overloads_should_accept_and_return_null()
        {
            var type = typeof(IBsonSerializerExtensions);

            var deserialize = Method(type, "Deserialize", typeof(IBsonSerializer), typeof(BsonDeserializationContext));
            Return(deserialize).ReadState.Should().Be(NullabilityState.Nullable);
            Param(deserialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(deserialize, 1).WriteState.Should().Be(NullabilityState.NotNull);

            var serialize = Method(type, "Serialize", typeof(IBsonSerializer), typeof(BsonSerializationContext), typeof(object));
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 2).WriteState.Should().Be(NullabilityState.Nullable);

            var toBsonValue = Method(type, "ToBsonValue", typeof(IBsonSerializer), typeof(object));
            Param(toBsonValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(toBsonValue, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Return(toBsonValue).ReadState.Should().Be(NullabilityState.NotNull);
            toBsonValue.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>().Should().BeNull(); // null maps to BsonNull.Value, never to null

            // behavior
            IBsonSerializer serializer = StringSerializer.Instance;
            serializer.ToBsonValue((object)null).Should().BeSameAs(BsonNull.Value);
            serializer.ToBsonValue((object)"a").Should().Be(new BsonString("a"));

            using var reader = new BsonDocumentReader(new BsonDocument("x", BsonNull.Value));
            reader.ReadStartDocument();
            reader.ReadName("x");
            serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader)).Should().BeNull();
        }

        [Fact]
        public void IBsonSerializerExtensions_serializer_lookups_should_return_non_null()
        {
            var type = typeof(IBsonSerializerExtensions);
            foreach (var name in new[] { "GetBaseTypeSerializer", "GetDerivedTypeSerializer" })
            {
                var method = Method(type, name, typeof(IBsonSerializer), typeof(Type));
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, name);
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
                Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull, name);
            }

            var getDiscriminatorConvention = Method(type, "GetDiscriminatorConvention", typeof(IBsonSerializer));
            Return(getDiscriminatorConvention).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getDiscriminatorConvention, 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            ((IBsonSerializer)StringSerializer.Instance).GetBaseTypeSerializer(typeof(object)).Should().NotBeNull();
            ((IBsonSerializer)ObjectSerializer.Instance).GetDerivedTypeSerializer(typeof(string)).Should().NotBeNull();
            ((IBsonSerializer)StringSerializer.Instance).GetDiscriminatorConvention().Should().NotBeNull();
            ((IBsonSerializer)ObjectSerializer.Instance).GetDiscriminatorConvention().Should().NotBeNull();
            Assert.Throws<ArgumentException>(() => ((IBsonSerializer)StringSerializer.Instance).GetBaseTypeSerializer(typeof(int)));
        }

        // ---- BsonSerializationContext / BsonDeserializationContext ----

        [Fact]
        public void BsonSerializationContext_Writer_non_null_and_IsDynamicType_nullable()
        {
            var type = typeof(BsonSerializationContext);
            Property(type, "Writer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "IsDynamicType").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(BsonSerializationContext.Builder), "Writer").ReadState.Should().Be(NullabilityState.NotNull);
            var builderIsDynamicType = Property(typeof(BsonSerializationContext.Builder), "IsDynamicType");
            builderIsDynamicType.ReadState.Should().Be(NullabilityState.Nullable);
            builderIsDynamicType.WriteState.Should().Be(NullabilityState.Nullable);

            var createRoot = type.GetMethods().Single(m => m.Name == "CreateRoot");
            Param(createRoot, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(createRoot, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Return(createRoot).ReadState.Should().Be(NullabilityState.NotNull);
            var with = Method(type, "With", typeof(Action<BsonSerializationContext.Builder>));
            Param(with, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => BsonSerializationContext.CreateRoot(null)).ParamName.Should().Be("writer");
            using var writer = new BsonDocumentWriter(new BsonDocument());
            var context = BsonSerializationContext.CreateRoot(writer, null);
            context.Writer.Should().BeSameAs(writer);
            context.IsDynamicType.Should().NotBeNull();
            context.With(null).Writer.Should().BeSameAs(writer);
            var noDynamic = BsonSerializationContext.CreateRoot(writer, b => b.IsDynamicType = null);
            noDynamic.IsDynamicType.Should().BeNull();
            noDynamic.With().IsDynamicType.Should().BeNull();
        }

        [Fact]
        public void BsonSerializationContext_null_IsDynamicType_should_be_tolerated_by_ObjectSerializer()
        {
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                var context = BsonSerializationContext.CreateRoot(writer, b => b.IsDynamicType = null);
                writer.WriteStartDocument();
                writer.WriteName("x");
                ObjectSerializer.Instance.Serialize(context, new BsonSerializationArgs { NominalType = typeof(object) }, new List<object> { 1 });
                writer.WriteEndDocument();
            }

            document["x"].IsBsonDocument.Should().BeTrue(); // not dynamic, so the discriminator wrapper is written
        }

        [Fact]
        public void BsonDeserializationContext_Reader_non_null_and_dynamic_serializers_nullable()
        {
            var type = typeof(BsonDeserializationContext);
            Property(type, "Reader").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(BsonDeserializationContext.Builder), "Reader").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "DynamicArraySerializer", "DynamicDocumentSerializer" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
                var builderProperty = Property(typeof(BsonDeserializationContext.Builder), name);
                builderProperty.ReadState.Should().Be(NullabilityState.Nullable, name);
                builderProperty.WriteState.Should().Be(NullabilityState.Nullable, name);
            }

            var createRoot = type.GetMethods().Single(m => m.Name == "CreateRoot");
            Param(createRoot, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(createRoot, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Return(createRoot).ReadState.Should().Be(NullabilityState.NotNull);
            var with = Method(type, "With", typeof(Action<BsonDeserializationContext.Builder>));
            Param(with, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => BsonDeserializationContext.CreateRoot(null)).ParamName.Should().Be("reader");
            using var reader = new BsonDocumentReader(new BsonDocument("x", new BsonArray { 1 }));
            var context = BsonDeserializationContext.CreateRoot(reader, b =>
            {
                b.DynamicArraySerializer = null;
                b.DynamicDocumentSerializer = null;
            });
            context.Reader.Should().BeSameAs(reader);
            context.DynamicArraySerializer.Should().BeNull();
            context.DynamicDocumentSerializer.Should().BeNull();
            context.With(null).DynamicArraySerializer.Should().BeNull();

            // ObjectSerializer checks for a null dynamic array serializer and reports the array as unsupported (not a NullReferenceException)
            reader.ReadStartDocument();
            reader.ReadName("x");
            Assert.Throws<FormatException>(() => ObjectSerializer.Instance.Deserialize(context));
        }

        // ---- BsonSerializationArgs / BsonDeserializationArgs ----

        [Fact]
        public void Args_NominalType_should_be_non_null()
        {
            Property(typeof(BsonSerializationArgs), "NominalType").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(BsonSerializationArgs), "NominalType").WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(BsonDeserializationArgs), "NominalType").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(BsonDeserializationArgs), "NominalType").WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(BsonSerializationArgs), typeof(Type), typeof(bool), typeof(bool)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            new BsonSerializationArgs(typeof(int), false, false).NominalType.Should().Be(typeof(int));
            new BsonDeserializationArgs { NominalType = typeof(int) }.NominalType.Should().Be(typeof(int));

            // default(args) is outside the contract (as default(BsonElement)): it is the "unset" sentinel the public
            // ToBson/ToJson/ToBsonDocument overloads take as a default parameter value and fill in before serializing.
            default(BsonSerializationArgs).NominalType.Should().BeNull();
            default(BsonDeserializationArgs).NominalType.Should().BeNull();
            1.ToJson(typeof(int), args: default).Should().Be("1");
            Assert.Throws<ArgumentException>(() => 1.ToJson(typeof(int), args: new BsonSerializationArgs { NominalType = typeof(long) }));
        }

        // ---- BsonSerializationInfo ----

        [Fact]
        public void BsonSerializationInfo_constructor_should_accept_null_element_name()
        {
            var ctor = Constructor(typeof(BsonSerializationInfo), typeof(string), typeof(IBsonSerializer), typeof(Type));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(BsonSerializationInfo), "ElementName").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(BsonSerializationInfo), "ElementPath").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(BsonSerializationInfo), "Serializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(BsonSerializationInfo), "NominalType").ReadState.Should().Be(NullabilityState.NotNull);

            var withNewName = Method(typeof(BsonSerializationInfo), "WithNewName", typeof(string));
            Param(withNewName, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(withNewName).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: array item infos are built with a null element name; the constructor has no guards
            var info = new BsonSerializationInfo(null, Int32Serializer.Instance, typeof(int));
            info.ElementName.Should().BeNull();
            info.ElementPath.Should().BeNull();
            info.WithNewName(null).ElementName.Should().BeNull();
            info.WithNewName("x").ElementName.Should().Be("x");
            BsonArraySerializer.Instance.TryGetItemSerializationInfo(out var itemInfo).Should().BeTrue();
            itemInfo.ElementName.Should().BeNull();
        }

        [Fact]
        public void BsonSerializationInfo_CreateWithPath_should_reject_null_path()
        {
            var createWithPath = Method(typeof(BsonSerializationInfo), "CreateWithPath", typeof(IEnumerable<string>), typeof(IBsonSerializer), typeof(Type));
            Param(createWithPath, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(createWithPath, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Param(createWithPath, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(createWithPath, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Return(createWithPath).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => BsonSerializationInfo.CreateWithPath(null, Int32Serializer.Instance, typeof(int)));
            var info = BsonSerializationInfo.CreateWithPath(new[] { "a", "b" }, Int32Serializer.Instance, typeof(int));
            info.ElementPath.Should().Equal("a", "b");
            Assert.Throws<InvalidOperationException>(() => info.ElementName);
        }

        [Fact]
        public void BsonSerializationInfo_value_helpers_should_carry_null_values()
        {
            var type = typeof(BsonSerializationInfo);
            var deserializeValue = Method(type, "DeserializeValue", typeof(BsonValue));
            Param(deserializeValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(deserializeValue).ReadState.Should().Be(NullabilityState.Nullable);
            var serializeValue = Method(type, "SerializeValue", typeof(object));
            Param(serializeValue, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(serializeValue).ReadState.Should().Be(NullabilityState.NotNull);
            var serializeValues = Method(type, "SerializeValues", typeof(IEnumerable));
            Param(serializeValues, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(serializeValues).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior
            var info = new BsonSerializationInfo("x", StringSerializer.Instance, typeof(string));
            info.SerializeValue(null).Should().Be(BsonNull.Value);
            info.SerializeValues(new[] { "a", null }).Should().Be(new BsonArray { "a", BsonNull.Value });
            info.DeserializeValue(BsonNull.Value).Should().BeNull();
            info.DeserializeValue(new BsonString("a")).Should().Be("a");
            Assert.Throws<ArgumentNullException>(() => info.DeserializeValue(null));
            Assert.Throws<NullReferenceException>(() => info.SerializeValues(null)); // pre-existing: foreach over null, no guard
            info.Equals(null).Should().BeFalse();
        }

        // ---- IBsonArraySerializer / IBsonDocumentSerializer ----

        [Fact]
        public void TryGet_serialization_info_should_use_NotNullWhen_true()
        {
            var tryGetItem = Method(typeof(IBsonArraySerializer), "TryGetItemSerializationInfo", typeof(BsonSerializationInfo).MakeByRefType());
            Param(tryGetItem, 0).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryGetItem.GetParameters()[0]).ReturnValue.Should().BeTrue();

            var tryGetMember = Method(typeof(IBsonDocumentSerializer), "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType());
            Param(tryGetMember, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(tryGetMember, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryGetMember.GetParameters()[1]).ReturnValue.Should().BeTrue();

            // behavior
            var classSerializer = (IBsonDocumentSerializer)BsonSerializer.LookupSerializer<ClassWithStringId>();
            classSerializer.TryGetMemberSerializationInfo("X", out var found).Should().BeTrue();
            found.Should().NotBeNull();
            classSerializer.TryGetMemberSerializationInfo("Missing", out var missing).Should().BeFalse();
            missing.Should().BeNull();
        }

        // ---- IBsonIdProvider ----

        [Fact]
        public void IBsonIdProvider_GetDocumentId_out_shapes()
        {
            var getDocumentId = typeof(IBsonIdProvider).GetMethod("GetDocumentId");
            var parameters = getDocumentId.GetParameters();
            Param(getDocumentId, 0).WriteState.Should().Be(NullabilityState.NotNull);

            // id may be null on a successful (true) call: out object? with no attribute
            Param(getDocumentId, 1).ReadState.Should().Be(NullabilityState.Nullable);
            parameters[1].GetCustomAttribute<NotNullWhenAttribute>().Should().BeNull();
            parameters[1].GetCustomAttribute<MaybeNullWhenAttribute>().Should().BeNull();

            // idNominalType is set whenever the call returns true
            Param(getDocumentId, 2).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(parameters[2]).ReturnValue.Should().BeTrue();

            // idGenerator may be null on a successful (true) call: out IIdGenerator? with no attribute
            Param(getDocumentId, 3).ReadState.Should().Be(NullabilityState.Nullable);
            parameters[3].GetCustomAttribute<NotNullWhenAttribute>().Should().BeNull();
            parameters[3].GetCustomAttribute<MaybeNullWhenAttribute>().Should().BeNull();

            var setDocumentId = typeof(IBsonIdProvider).GetMethod("SetDocumentId");
            Param(setDocumentId, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(setDocumentId, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: BsonDocumentSerializer returns true with a null id when _id is missing
            IBsonIdProvider documentProvider = BsonDocumentSerializer.Instance;
            documentProvider.GetDocumentId(new BsonDocument(), out var id, out var idNominalType, out var idGenerator).Should().BeTrue();
            id.Should().BeNull();
            idNominalType.Should().Be(typeof(BsonValue));
            idGenerator.Should().BeSameAs(BsonObjectIdGenerator.Instance);
            Assert.Throws<ArgumentNullException>(() => documentProvider.SetDocumentId(new BsonDocument(), null)).ParamName.Should().Be("id");

            // behavior: a class-mapped string Id returns true with a null id and no id generator
            var classProvider = (IBsonIdProvider)BsonSerializer.LookupSerializer<ClassWithStringId>();
            classProvider.GetDocumentId(new ClassWithStringId(), out var classId, out var classIdNominalType, out var classIdGenerator).Should().BeTrue();
            classId.Should().BeNull();
            classIdNominalType.Should().Be(typeof(string));
            classIdGenerator.Should().BeNull();
        }

        // ---- IIdGenerator ----

        [Fact]
        public void IIdGenerator_container_and_id_should_be_nullable()
        {
            var generateId = typeof(IIdGenerator).GetMethod("GenerateId");
            Return(generateId).ReadState.Should().Be(NullabilityState.NotNull);
            Param(generateId, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(generateId, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(typeof(IIdGenerator).GetMethod("IsEmpty"), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: IsEmpty(null) is the point of NullIdChecker; the driver passes a null container
            NullIdChecker.Instance.IsEmpty(null).Should().BeTrue();
            BsonObjectIdGenerator.Instance.IsEmpty(null).Should().BeTrue();
            BsonObjectIdGenerator.Instance.GenerateId(null, new BsonDocument()).Should().NotBeNull();
            Assert.Throws<InvalidOperationException>(() => NullIdChecker.Instance.GenerateId(null, new object()));
        }

        // ---- options and id generators ----

        [Fact]
        public void RepresentationConverter_Equals_should_accept_null()
        {
            var equals = Method(typeof(RepresentationConverter), "Equals", typeof(object));
            Param(equals, 0).WriteState.Should().Be(NullabilityState.Nullable);

            var converter = new RepresentationConverter(true, false);
            converter.Equals(null).Should().BeFalse();
            converter.Equals(new RepresentationConverter(true, false)).Should().BeTrue();
            converter.Equals(new RepresentationConverter(false, false)).Should().BeFalse();
        }

        public static IEnumerable<object[]> IdGeneratorTypes() => new[]
        {
            new object[] { typeof(AscendingGuidGenerator) },
            new object[] { typeof(BsonBinaryDataGuidGenerator) },
            new object[] { typeof(BsonObjectIdGenerator) },
            new object[] { typeof(CombGuidGenerator) },
            new object[] { typeof(GuidGenerator) },
            new object[] { typeof(NullIdChecker) },
            new object[] { typeof(ObjectIdGenerator) },
            new object[] { typeof(StringObjectIdGenerator) },
            new object[] { typeof(ZeroIdChecker<int>) }
        };

        [Theory]
        [MemberData(nameof(IdGeneratorTypes))]
        public void IdGenerators_should_have_nullable_container_and_id_and_non_null_result(Type type)
        {
            var generateId = Method(type, "GenerateId", typeof(object), typeof(object));
            Return(generateId).ReadState.Should().Be(NullabilityState.NotNull);
            Param(generateId, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(generateId, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "IsEmpty", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: every generator treats a null id as empty
            var generator = type == typeof(BsonBinaryDataGuidGenerator)
                ? BsonBinaryDataGuidGenerator.StandardInstance
                : (IIdGenerator)Activator.CreateInstance(type);
            generator.IsEmpty(null).Should().BeTrue();
        }

        [Fact]
        public void IdGenerators_GenerateId_should_return_values_and_accept_null_container()
        {
            var document = new object();
            AscendingGuidGenerator.Instance.GenerateId(null, document).Should().BeOfType<Guid>();
            BsonBinaryDataGuidGenerator.StandardInstance.GenerateId(null, document).Should().BeOfType<BsonBinaryData>();
            BsonObjectIdGenerator.Instance.GenerateId(null, document).Should().BeOfType<BsonObjectId>();
            CombGuidGenerator.Instance.GenerateId(null, document).Should().BeOfType<Guid>();
            GuidGenerator.Instance.GenerateId(null, document).Should().BeOfType<Guid>();
            ObjectIdGenerator.Instance.GenerateId(null, document).Should().BeOfType<ObjectId>();
            StringObjectIdGenerator.Instance.GenerateId(null, document).Should().BeOfType<string>();
            Assert.Throws<InvalidOperationException>(() => NullIdChecker.Instance.GenerateId(null, document));
            Assert.Throws<InvalidOperationException>(() => new ZeroIdChecker<int>().GenerateId(null, document));
        }

        [Fact]
        public void IdGenerators_IsEmpty_should_still_distinguish_empty_from_non_empty()
        {
            AscendingGuidGenerator.Instance.IsEmpty(Guid.Empty).Should().BeTrue();
            AscendingGuidGenerator.Instance.IsEmpty(Guid.NewGuid()).Should().BeFalse();
            BsonObjectIdGenerator.Instance.IsEmpty(BsonNull.Value).Should().BeTrue();
            ObjectIdGenerator.Instance.IsEmpty(ObjectId.GenerateNewId()).Should().BeFalse();
            StringObjectIdGenerator.Instance.IsEmpty("").Should().BeTrue();
            StringObjectIdGenerator.Instance.IsEmpty("x").Should().BeFalse();
            NullIdChecker.Instance.IsEmpty(1).Should().BeFalse();
            new ZeroIdChecker<int>().IsEmpty(0).Should().BeTrue();
        }

        [Fact]
        public void IdGenerator_Instance_properties_should_be_non_null()
        {
            var instances = new (Type Type, string Name)[]
            {
                (typeof(AscendingGuidGenerator), "Instance"),
                (typeof(BsonObjectIdGenerator), "Instance"),
                (typeof(CombGuidGenerator), "Instance"),
                (typeof(GuidGenerator), "Instance"),
                (typeof(NullIdChecker), "Instance"),
                (typeof(ObjectIdGenerator), "Instance"),
                (typeof(StringObjectIdGenerator), "Instance"),
                (typeof(BsonBinaryDataGuidGenerator), "CSharpLegacyInstance"),
                (typeof(BsonBinaryDataGuidGenerator), "JavaLegacyInstance"),
                (typeof(BsonBinaryDataGuidGenerator), "PythonLegacyInstance"),
                (typeof(BsonBinaryDataGuidGenerator), "StandardInstance"),
                (typeof(BsonBinaryDataGuidGenerator), "UnspecifedInstance")
            };
            foreach (var (type, name) in instances)
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{name}");
                type.GetProperty(name).GetValue(null).Should().NotBeNull();
            }
            BsonBinaryDataGuidGenerator.GetInstance(GuidRepresentation.Standard).Should().BeSameAs(BsonBinaryDataGuidGenerator.StandardInstance);
        }

        [Fact]
        public void AscendingGuidGenerator_GenerateId_should_reject_null_machineProcessId()
        {
            var method = Method(typeof(AscendingGuidGenerator), "GenerateId", typeof(long), typeof(byte[]), typeof(int));
            Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<ArgumentNullException>(() => AscendingGuidGenerator.Instance.GenerateId(1L, null, 1));
        }

        // ---- configurable / dictionary / discriminator interfaces ----

        [Fact]
        public void Configurable_interfaces_should_be_non_null()
        {
            Property(typeof(IBsonDictionarySerializer), "KeySerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IBsonDictionarySerializer), "ValueSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IChildSerializerConfigurable), "ChildSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            var withChildSerializer = typeof(IChildSerializerConfigurable).GetMethod("WithChildSerializer");
            Param(withChildSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withChildSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            var childSerializers = Property(typeof(IMultipleChildSerializersConfigurable), "ChildSerializers");
            childSerializers.ReadState.Should().Be(NullabilityState.NotNull);
            childSerializers.ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            var withChildSerializers = typeof(IMultipleChildSerializersConfigurable).GetMethod("WithChildSerializers");
            Param(withChildSerializers, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withChildSerializers, 0).ElementType.WriteState.Should().Be(NullabilityState.NotNull);
            Return(withChildSerializers).ReadState.Should().Be(NullabilityState.NotNull);
            Return(typeof(IRepresentationConfigurable).GetMethod("WithRepresentation")).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IRepresentationConverterConfigurable), "Converter").ReadState.Should().Be(NullabilityState.NotNull);
            var withConverter = typeof(IRepresentationConverterConfigurable).GetMethod("WithConverter");
            Param(withConverter, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withConverter).ReadState.Should().Be(NullabilityState.NotNull);
            Return(typeof(IDictionaryRepresentationConfigurable).GetMethod("WithDictionaryRepresentation")).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IHasDiscriminatorConvention), "DiscriminatorConvention").ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            IBsonDictionarySerializer dictionarySerializer = new DictionaryInterfaceImplementerSerializer<Dictionary<string, int>>();
            dictionarySerializer.KeySerializer.Should().NotBeNull();
            dictionarySerializer.ValueSerializer.Should().NotBeNull();
            ((IMultipleChildSerializersConfigurable)dictionarySerializer).ChildSerializers.Should().OnlyContain(s => s != null);

            IChildSerializerConfigurable nullableSerializer = new NullableSerializer<int>();
            nullableSerializer.ChildSerializer.Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => nullableSerializer.WithChildSerializer(null));

            ((IRepresentationConverterConfigurable)Int32Serializer.Instance).Converter.Should().NotBeNull();
            ((IRepresentationConfigurable)Int32Serializer.Instance).WithRepresentation(BsonType.Int64).Should().NotBeNull();
            ((IHasDiscriminatorConvention)ObjectSerializer.Instance).DiscriminatorConvention.Should().NotBeNull();
            ((IHasDiscriminatorConvention)BsonSerializer.LookupSerializer<ClassWithStringId>()).DiscriminatorConvention.Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => new ObjectSerializer((IDiscriminatorConvention)null));
        }

        // ---- serializer base classes ----

        public class BaseTestClass
        {
            public int X { get; set; }
        }

        public sealed class BaseTestSealedClass
        {
            public int X { get; set; }
        }

        public abstract class BaseTestAbstractClass
        {
        }

        private class CountingClassSerializer : ClassSerializerBase<BaseTestClass>
        {
            public int DeserializeValueCalls { get; private set; }
            public int SerializeValueCalls { get; private set; }

            protected override BaseTestClass DeserializeValue(BsonDeserializationContext context, BsonDeserializationArgs args)
            {
                DeserializeValueCalls++;
                var reader = context.Reader;
                reader.ReadStartDocument();
                var x = reader.ReadInt32("X");
                reader.ReadEndDocument();
                return new BaseTestClass { X = x };
            }

            protected override void SerializeValue(BsonSerializationContext context, BsonSerializationArgs args, BaseTestClass value)
            {
                SerializeValueCalls++;
                var writer = context.Writer;
                writer.WriteStartDocument();
                writer.WriteInt32("X", value.X);
                writer.WriteEndDocument();
            }
        }

        private class CountingSealedClassSerializer : SealedClassSerializerBase<BaseTestSealedClass>
        {
            public int DeserializeValueCalls { get; private set; }
            public int SerializeValueCalls { get; private set; }

            protected override BaseTestSealedClass DeserializeValue(BsonDeserializationContext context, BsonDeserializationArgs args)
            {
                DeserializeValueCalls++;
                return new BaseTestSealedClass { X = context.Reader.ReadInt32() };
            }

            protected override void SerializeValue(BsonSerializationContext context, BsonSerializationArgs args, BaseTestSealedClass value)
            {
                SerializeValueCalls++;
                context.Writer.WriteInt32(value.X);
            }
        }

        private class RecordingSerializer : SerializerBase<BaseTestClass>
        {
            public bool SerializeCalled { get; private set; }
            public BaseTestClass LastValue { get; private set; }

            public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, BaseTestClass value)
            {
                SerializeCalled = true;
                LastValue = value;
                context.Writer.WriteNull();
            }
        }

        private static BsonValue SerializeToValue<T>(IBsonSerializer<T> serializer, T value)
        {
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = typeof(T) }, value);
                writer.WriteEndDocument();
            }
            return document["v"];
        }

        private static T DeserializeFromValue<T>(IBsonSerializer<T> serializer, BsonValue value)
        {
            using (var reader = new BsonDocumentReader(new BsonDocument("v", value)))
            {
                reader.ReadStartDocument();
                reader.ReadName("v");
                var result = serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader), new BsonDeserializationArgs { NominalType = typeof(T) });
                reader.ReadEndDocument();
                return result;
            }
        }

        // the nullability the compiler recorded for a generic type parameter's 'class' constraint (2 = 'class?', 1 = 'class'):
        // its own NullableAttribute, else the declaring type's NullableContextAttribute; null when there is neither (oblivious)
        private static byte? GenericParameterNullableFlag(Type openGenericType)
        {
            var attribute =
                openGenericType.GetGenericArguments()[0].CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute") ??
                openGenericType.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableContextAttribute");
            return attribute == null ? null : (byte)attribute.ConstructorArguments[0].Value;
        }

        private static MethodInfo NonPublicMethod(Type type, string name)
        {
            var method = type.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        [Fact]
        public void SerializerBase_TValue_should_carry_its_own_nullability()
        {
            // decision 1: no 'TValue?' on the generic base; the type argument decides (SerializerBase<string?> vs SerializerBase<string>)
            var openType = typeof(SerializerBase<>);
            var deserialize = openType.GetMethods().Single(m => m.Name == "Deserialize");
            var serialize = openType.GetMethods().Single(m => m.Name == "Serialize");
            Return(deserialize).ReadState.Should().NotBe(NullabilityState.Unknown);
            Param(serialize, 2).WriteState.Should().NotBe(NullabilityState.Unknown);
            IsAnnotatedNullable(deserialize.ReturnParameter).Should().BeFalse();
            IsAnnotatedNullable(serialize.GetParameters()[2]).Should().BeFalse();
            Param(deserialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(openType, "ValueType").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(openType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(NonPublicMethod(openType, "CreateCannotBeDeserializedException")).ReadState.Should().Be(NullabilityState.NotNull);
            Return(NonPublicMethod(openType, "CreateCannotBeSerializedException")).ReadState.Should().Be(NullabilityState.NotNull);
            Return(NonPublicMethod(openType, "CreateCannotDeserializeFromBsonTypeException")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(NonPublicMethod(openType, "EnsureBsonTypeEquals"), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            var serializer = new RecordingSerializer();
            serializer.Equals(null).Should().BeFalse();
            serializer.Equals(new RecordingSerializer()).Should().BeTrue();
            serializer.Equals(new CountingClassSerializer()).Should().BeFalse();
            Assert.Throws<NotSupportedException>(() => DeserializeFromValue(serializer, new BsonInt32(1)));
        }

        [Fact]
        public void SerializerBase_explicit_untyped_members_should_carry_null()
        {
            var openType = typeof(SerializerBase<>);
            var deserialize = NonPublicMethod(openType, "MongoDB.Bson.Serialization.IBsonSerializer.Deserialize");
            var serialize = NonPublicMethod(openType, "MongoDB.Bson.Serialization.IBsonSerializer.Serialize");
            Return(deserialize).ReadState.Should().Be(NullabilityState.Nullable);
            Param(serialize, 2).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: the untyped Serialize forwards null unchanged to the typed Serialize of a reference-type serializer...
            var serializer = new RecordingSerializer();
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                ((IBsonSerializer)serializer).Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = typeof(BaseTestClass) }, null);
                writer.WriteEndDocument();
            }
            serializer.SerializeCalled.Should().BeTrue();
            serializer.LastValue.Should().BeNull();

            // ...and the unboxing cast of a value-type serializer throws NullReferenceException, as before
            using (var writer = new BsonDocumentWriter(new BsonDocument()))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                Assert.Throws<NullReferenceException>(() => ((IBsonSerializer)Int32Serializer.Instance).Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = typeof(int) }, null));
            }

            // ...while for Nullable<T> the cast yields null, which the typed Serialize writes as BSON null
            var nullableDocument = new BsonDocument();
            using (var writer = new BsonDocumentWriter(nullableDocument))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                ((IBsonSerializer)new NullableSerializer<int>()).Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = typeof(int?) }, null);
                writer.WriteEndDocument();
            }
            nullableDocument["v"].Should().Be(BsonNull.Value);

            // the untyped Deserialize returns null for BSON null
            using (var reader = new BsonDocumentReader(new BsonDocument("v", BsonNull.Value)))
            {
                reader.ReadStartDocument();
                reader.ReadName("v");
                ((IBsonSerializer)new CountingClassSerializer()).Deserialize(BsonDeserializationContext.CreateRoot(reader), new BsonDeserializationArgs { NominalType = typeof(BaseTestClass) }).Should().BeNull();
            }
        }

        [Fact]
        public void ClassSerializerBase_should_round_trip_null_without_calling_the_value_hooks()
        {
            // decision 3: TValue may be nullable (ClassSerializerBase<TClass?>); the base filters null before the hooks, which are non-null
            var openType = typeof(ClassSerializerBase<>);
            GenericParameterNullableFlag(openType).Should().Be(2);
            var deserializeValue = NonPublicMethod(openType, "DeserializeValue");
            var serializeValue = NonPublicMethod(openType, "SerializeValue");
            Attribute<NotNullAttribute>(deserializeValue.ReturnParameter);
            Attribute<DisallowNullAttribute>(serializeValue.GetParameters()[2]);
            Param(deserializeValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serializeValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var getActualType = NonPublicMethod(openType, "GetActualType");
            Return(getActualType).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getActualType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var deserialize = openType.GetMethods().Single(m => m.Name == "Deserialize");
            IsAnnotatedNullable(deserialize.ReturnParameter).Should().BeFalse();

            // behavior: null <-> BSON null, hooks not called
            var serializer = new CountingClassSerializer();
            SerializeToValue(serializer, null).Should().Be(BsonNull.Value);
            DeserializeFromValue(serializer, BsonNull.Value).Should().BeNull();
            serializer.SerializeValueCalls.Should().Be(0);
            serializer.DeserializeValueCalls.Should().Be(0);

            // a non-null value goes through the hooks
            var bson = SerializeToValue(serializer, new BaseTestClass { X = 1 });
            bson.Should().Be(new BsonDocument("X", 1));
            DeserializeFromValue(serializer, bson).X.Should().Be(1);
            serializer.SerializeValueCalls.Should().Be(1);
            serializer.DeserializeValueCalls.Should().Be(1);
        }

        [Fact]
        public void SealedClassSerializerBase_should_round_trip_null_without_calling_the_value_hooks()
        {
            var openType = typeof(SealedClassSerializerBase<>);
            GenericParameterNullableFlag(openType).Should().Be(2);
            var deserializeValue = NonPublicMethod(openType, "DeserializeValue");
            var serializeValue = NonPublicMethod(openType, "SerializeValue");
            Attribute<NotNullAttribute>(deserializeValue.ReturnParameter);
            Attribute<DisallowNullAttribute>(serializeValue.GetParameters()[2]);
            Param(deserializeValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serializeValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var deserialize = openType.GetMethods().Single(m => m.Name == "Deserialize");
            IsAnnotatedNullable(deserialize.ReturnParameter).Should().BeFalse();

            // behavior
            var serializer = new CountingSealedClassSerializer();
            SerializeToValue(serializer, null).Should().Be(BsonNull.Value);
            DeserializeFromValue(serializer, BsonNull.Value).Should().BeNull();
            serializer.SerializeValueCalls.Should().Be(0);
            serializer.DeserializeValueCalls.Should().Be(0);

            SerializeToValue(serializer, new BaseTestSealedClass { X = 2 }).Should().Be(new BsonInt32(2));
            DeserializeFromValue(serializer, new BsonInt32(2)).X.Should().Be(2);
            serializer.SerializeValueCalls.Should().Be(1);
            serializer.DeserializeValueCalls.Should().Be(1);
        }

        [Fact]
        public void AbstractClassSerializer_should_round_trip_null()
        {
            GenericParameterNullableFlag(typeof(AbstractClassSerializer<>)).Should().Be(2);

            // behavior: null <-> BSON null; a non-null document of the abstract type itself still cannot be deserialized
            var serializer = new AbstractClassSerializer<BaseTestAbstractClass>();
            SerializeToValue(serializer, null).Should().Be(BsonNull.Value);
            DeserializeFromValue(serializer, BsonNull.Value).Should().BeNull();
            Assert.Throws<NotSupportedException>(() => DeserializeFromValue(serializer, new BsonDocument()));
        }

        [Fact]
        public void BsonValueSerializerBase_should_reject_null()
        {
            var openType = typeof(BsonValueSerializerBase<>);
            var deserialize = openType.GetMethods().Single(m => m.Name == "Deserialize");
            var serialize = openType.GetMethods().Single(m => m.Name == "Serialize");
            var deserializeValue = NonPublicMethod(openType, "DeserializeValue");
            var serializeValue = NonPublicMethod(openType, "SerializeValue");
            // TBsonValue's non-nullability is recorded on its 'BsonValue' constraint, which NullabilityInfoContext reports as Unknown
            // for TBsonValue-typed members, so check the non-generic parameters' state and that no 'TBsonValue?' was written
            Param(deserialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(deserializeValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serializeValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            IsAnnotatedNullable(deserialize.ReturnParameter).Should().BeFalse();
            IsAnnotatedNullable(serialize.GetParameters()[2]).Should().BeFalse();
            IsAnnotatedNullable(deserializeValue.ReturnParameter).Should().BeFalse();
            IsAnnotatedNullable(serializeValue.GetParameters()[2]).Should().BeFalse();

            // behavior: C# null cannot be serialized and BSON null is not a BsonInt32
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(BsonInt32Serializer.Instance, null));
            Assert.Throws<FormatException>(() => DeserializeFromValue(BsonInt32Serializer.Instance, BsonNull.Value));
            DeserializeFromValue(BsonInt32Serializer.Instance, new BsonInt32(3)).Should().Be(new BsonInt32(3));
        }

        [Fact]
        public void StructSerializerBase_untyped_null_should_still_throw()
        {
            // StructSerializerBase<TValue> declares no members, so there is no annotation to observe; pin the null behavior inherited from SerializerBase
            Assert.Throws<NullReferenceException>(() => SerializeToValueUntyped(Int32Serializer.Instance, null));
            Assert.Throws<FormatException>(() => DeserializeFromValue(Int32Serializer.Instance, BsonNull.Value));
        }

        private static void SerializeToValueUntyped(IBsonSerializer serializer, object value)
        {
            using (var writer = new BsonDocumentWriter(new BsonDocument()))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = serializer.ValueType }, value);
            }
        }

        [Fact]
        public void SerializerHelper_members_should_be_non_null()
        {
            var constructor = Constructor(typeof(SerializerHelper), typeof(SerializerHelper.Member[]));
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 0).ElementType.WriteState.Should().Be(NullabilityState.NotNull);
            var deserializeMembers = Method(typeof(SerializerHelper), "DeserializeMembers", typeof(BsonDeserializationContext), typeof(Action<string, long>));
            Param(deserializeMembers, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(deserializeMembers, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(deserializeMembers, 1).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            var memberConstructor = Constructor(typeof(SerializerHelper.Member), typeof(string), typeof(long), typeof(bool));
            Param(memberConstructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(SerializerHelper.Member), "ElementName").ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => new SerializerHelper(null));
            Assert.Throws<ArgumentException>(() => new SerializerHelper.Member(null, 1));
            Assert.Throws<ArgumentException>(() => new SerializerHelper.Member("", 1));

            var helper = new SerializerHelper(new SerializerHelper.Member("a", 1), new SerializerHelper.Member("*", 2, isOptional: true));
            var names = new List<string>();
            using (var reader = new BsonDocumentReader(new BsonDocument { { "a", 1 }, { "b", 2 } }))
            {
                var found = helper.DeserializeMembers(BsonDeserializationContext.CreateRoot(reader), (name, flag) => { names.Add(name); reader.SkipValue(); });
                found.Should().Be(3);
            }
            names.Should().Equal("a", "b");

            using (var reader = new BsonDocumentReader(new BsonDocument("b", 2)))
            {
                var exception = Assert.Throws<BsonSerializationException>(() => helper.DeserializeMembers(BsonDeserializationContext.CreateRoot(reader), (name, flag) => reader.SkipValue()));
                exception.Message.Should().Contain("'a'");
            }
        }

        // ---- scalar and BCL-type serializers ----

        public static IEnumerable<object[]> ScalarSerializerTypes() => new[]
        {
            typeof(BooleanSerializer), typeof(ByteSerializer), typeof(CharSerializer), typeof(CultureInfoSerializer),
            typeof(DateOnlySerializer), typeof(DateTimeOffsetSerializer), typeof(DateTimeSerializer), typeof(Decimal128Serializer),
            typeof(DecimalSerializer), typeof(DoubleSerializer), typeof(GuidSerializer), typeof(HalfSerializer),
            typeof(IPAddressSerializer), typeof(IPEndPointSerializer), typeof(Int16Serializer), typeof(Int32Serializer),
            typeof(Int64Serializer), typeof(ObjectIdSerializer), typeof(RegexSerializer), typeof(SByteSerializer),
            typeof(SingleSerializer), typeof(StringSerializer), typeof(TimeOnlySerializer), typeof(TimeSpanSerializer),
            typeof(UInt16Serializer), typeof(UInt32Serializer), typeof(UInt64Serializer), typeof(UriSerializer),
            typeof(VersionSerializer)
        }.Select(t => new object[] { t });

        [Theory]
        [MemberData(nameof(ScalarSerializerTypes))]
        public void Scalar_serializers_members_should_be_annotated(Type type)
        {
            // Equals(object?) per BCL; static instances, reference-typed constructor parameters (RepresentationConverter),
            // reference-typed properties (Converter) and the With* reconfiguration methods are all non-null
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{property.Name}");
                property.GetValue(null).Should().NotBeNull();
            }
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => !p.PropertyType.IsValueType))
            {
                __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{property.Name}");
            }
            foreach (var constructor in type.GetConstructors())
            {
                foreach (var parameter in constructor.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}({parameter.Name})");
                }
            }
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.StartsWith("With")))
            {
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{method.Name}");
                foreach (var parameter in method.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{method.Name}({parameter.Name})");
                }
            }

            // behavior
            var serializer = Activator.CreateInstance(type);
            serializer.Equals(null).Should().BeFalse();
            serializer.Equals(Activator.CreateInstance(type)).Should().BeTrue();
            if (serializer is IRepresentationConfigurable configurable)
            {
                var reconfigured = configurable.WithRepresentation(configurable.Representation);
                reconfigured.Should().BeOfType(type).And.Be(serializer); // GuidSerializer returns a new equal instance, the others return this
            }
        }

        public static IEnumerable<object[]> ValueTypeScalarSerializerTypes() =>
            ScalarSerializerTypes().Where(row => ((IBsonSerializer)Activator.CreateInstance((Type)row[0])).ValueType.IsValueType);

        [Theory]
        [MemberData(nameof(ValueTypeScalarSerializerTypes))]
        public void Value_type_scalar_serializers_should_reject_null(Type type)
        {
            // decision 4: no '?' for value types; pin that BSON null and an untyped C# null are still rejected
            var serializer = (IBsonSerializer)Activator.CreateInstance(type);
            if (type == typeof(BooleanSerializer))
            {
                DeserializeFromValueUntyped(serializer, BsonNull.Value).Should().Be(false); // BooleanSerializer reads BSON null as false
            }
            else
            {
                Assert.Throws<FormatException>(() => DeserializeFromValueUntyped(serializer, BsonNull.Value));
            }
            Assert.Throws<NullReferenceException>(() => SerializeToValueUntyped(serializer, null));
        }

        private static object DeserializeFromValueUntyped(IBsonSerializer serializer, BsonValue value)
        {
            using (var reader = new BsonDocumentReader(new BsonDocument("v", value)))
            {
                reader.ReadStartDocument();
                reader.ReadName("v");
                return serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader), new BsonDeserializationArgs { NominalType = serializer.ValueType });
            }
        }

        // the nullability of TValue as seen by a consumer of the concrete serializer (resolved through its base type argument)
        private static NullabilityState ConcreteDeserializeReturnState(Type type) =>
            Return(Method(type, "Deserialize", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs))).ReadState;

        private static NullabilityState ConcreteSerializeValueState(Type type) =>
            Param(type.GetMethods().Single(m => m.Name == "Serialize" && m.GetParameters().Length == 3 && m.GetParameters()[2].ParameterType != typeof(object)), 2).WriteState;

        // the nullability the compiler recorded for the (single) type argument of a type's generic base class
        // (2 = 'T?', 1 = 'T'): the last byte of the NullableAttribute on the type definition; null when absent (oblivious)
        private static byte? BaseTypeArgumentNullableFlag(Type type)
        {
            var attribute = type.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            if (attribute == null)
            {
                return null;
            }

            var argument = attribute.ConstructorArguments[0];
            return argument.Value is byte b
                ? b
                : (byte)((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).Last().Value;
        }

        private static void AssertNullRoundTrip<T>(IBsonSerializer<T> serializer) where T : class
        {
            SerializeToValue(serializer, null).Should().Be(BsonNull.Value);
            DeserializeFromValue(serializer, BsonNull.Value).Should().BeNull();
        }

        [Fact]
        public void Reference_type_scalar_serializers_should_declare_nullable_value_type()
        {
            // decision 1: these derive from ClassSerializerBase/SealedClassSerializerBase, which map BSON null <-> C# null,
            // so null is a reachable value and each declares <T?>; the DeserializeValue/SerializeValue hooks stay non-null
            var types = new[]
            {
                typeof(CultureInfoSerializer), typeof(IPAddressSerializer), typeof(IPEndPointSerializer), typeof(RegexSerializer),
                typeof(StringSerializer), typeof(UriSerializer), typeof(VersionSerializer)
            };
            foreach (var type in types)
            {
                BaseTypeArgumentNullableFlag(type).Should().Be(2, type.Name); // the base type argument is written 'T?'
                ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.Nullable, type.Name);
                ConcreteSerializeValueState(type).Should().Be(NullabilityState.Nullable, type.Name);
                var deserializeValue = type.GetMethod("DeserializeValue", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (deserializeValue != null) // RegexSerializer overrides Deserialize/Serialize instead
                {
                    Return(deserializeValue).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                    var serializeValue = type.GetMethod("SerializeValue", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    Param(serializeValue, 2).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                }
            }

            // behavior: C# null -> BSON null -> C# null for every one of them
            AssertNullRoundTrip(new CultureInfoSerializer());
            AssertNullRoundTrip(new IPAddressSerializer());
            AssertNullRoundTrip(new IPEndPointSerializer());
            AssertNullRoundTrip(new RegexSerializer());
            AssertNullRoundTrip(new RegexSerializer(BsonType.String));
            AssertNullRoundTrip(StringSerializer.Instance);
            AssertNullRoundTrip(new StringSerializer(BsonType.ObjectId)); // null never reaches ObjectId.Parse
            AssertNullRoundTrip(new StringSerializer(BsonType.Symbol));
            AssertNullRoundTrip(new UriSerializer());
            AssertNullRoundTrip(new VersionSerializer());
            AssertNullRoundTrip(new VersionSerializer(BsonType.Document));
        }

        [Fact]
        public void StringSerializer_should_deserialize_BsonNull_and_reject_other_types()
        {
            DeserializeFromValue(StringSerializer.Instance, BsonNull.Value).Should().BeNull();
            DeserializeFromValue(StringSerializer.Instance, new BsonString("a")).Should().Be("a");
            DeserializeFromValue(new StringSerializer(BsonType.ObjectId), ObjectId.Empty).Should().Be(ObjectId.Empty.ToString());
            Assert.Throws<FormatException>(() => DeserializeFromValue(StringSerializer.Instance, new BsonInt32(1)));
        }

        [Fact]
        public void CultureInfoSerializer_document_form_should_require_Name()
        {
            // the Name member is required (SerializerHelper throws when it is missing), so a deserialized CultureInfo never sees a null name
            var serializer = new CultureInfoSerializer();
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(serializer, new BsonDocument("UseUserOverride", false)));
            DeserializeFromValue(serializer, new BsonDocument { { "Name", "en-US" }, { "UseUserOverride", false } }).Name.Should().Be("en-US");
        }

        [Fact]
        public void Numeric_serializers_RepresentationConverter_is_non_null_but_unguarded()
        {
            // the converter parameter is non-null (as IRepresentationConverterConfigurable.Converter/WithConverter), but there is
            // no guard: a null converter is accepted and only fails when a conversion is needed (unchanged)
            var serializer = new Int32Serializer(BsonType.Int32, null);
            serializer.Converter.Should().BeNull();
            DeserializeFromValue(serializer, new BsonInt32(1)).Should().Be(1);
            Assert.Throws<NullReferenceException>(() => DeserializeFromValue(serializer, new BsonInt64(1)));
            ((IRepresentationConverterConfigurable)Int32Serializer.Instance).WithConverter(new RepresentationConverter(true, true)).Should().BeOfType<Int32Serializer>();
        }

        // ---- BsonValue and BSON-document serializers ----

        public static IEnumerable<object[]> BsonValueSerializerTypes() => new[]
        {
            typeof(BsonArraySerializer), typeof(BsonBinaryDataSerializer), typeof(BsonBooleanSerializer), typeof(BsonDateTimeSerializer),
            typeof(BsonDecimal128Serializer), typeof(BsonDocumentSerializer), typeof(BsonDoubleSerializer), typeof(BsonInt32Serializer),
            typeof(BsonInt64Serializer), typeof(BsonJavaScriptSerializer), typeof(BsonJavaScriptWithScopeSerializer), typeof(BsonMaxKeySerializer),
            typeof(BsonMinKeySerializer), typeof(BsonNullSerializer), typeof(BsonObjectIdSerializer), typeof(BsonRegularExpressionSerializer),
            typeof(BsonStringSerializer), typeof(BsonSymbolSerializer), typeof(BsonTimestampSerializer), typeof(BsonUndefinedSerializer),
            typeof(BsonValueSerializer), typeof(LazyBsonDocumentSerializer), typeof(RawBsonDocumentSerializer)
        }.Select(t => new object[] { t });

        [Theory]
        [MemberData(nameof(BsonValueSerializerTypes))]
        public void BsonValue_serializers_should_be_non_null_and_reject_CSharp_null(Type type)
        {
            // BsonValueSerializerBase<T> rejects C# null in Serialize and its DeserializeValue never returns null, so every
            // BsonValue serializer declares a non-null T; the static instances and the value hooks are non-null
            ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.NotNull, type.Name);
            ConcreteSerializeValueState(type).Should().Be(NullabilityState.NotNull, type.Name);
            Return(NonPublicMethod(type, "DeserializeValue")).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            Param(NonPublicMethod(type, "SerializeValue"), 2).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{property.Name}");
                property.GetValue(null).Should().NotBeNull();
            }

            // behavior: C# null is rejected; BSON null is rejected unless the serializer's type is BsonNull (or any BsonValue)
            var serializer = (IBsonSerializer)Activator.CreateInstance(type);
            Assert.Throws<BsonSerializationException>(() => SerializeToValueUntyped(serializer, null));
            if (type == typeof(BsonNullSerializer) || type == typeof(BsonValueSerializer))
            {
                DeserializeFromValueUntyped(serializer, BsonNull.Value).Should().BeSameAs(BsonNull.Value);
            }
            else
            {
                Assert.Throws<FormatException>(() => DeserializeFromValueUntyped(serializer, BsonNull.Value));
            }
        }

        [Fact]
        public void BsonValueSerializer_should_serialize_BsonNull_but_not_CSharp_null()
        {
            SerializeToValue(BsonValueSerializer.Instance, BsonNull.Value).Should().BeSameAs(BsonNull.Value);
            DeserializeFromValue(BsonValueSerializer.Instance, BsonNull.Value).Should().BeSameAs(BsonNull.Value);
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(BsonValueSerializer.Instance, null));
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(BsonStringSerializer.Instance, null));
            Assert.Throws<FormatException>(() => DeserializeFromValue(BsonStringSerializer.Instance, BsonNull.Value));
            SerializeToValue(BsonNullSerializer.Instance, BsonNull.Value).Should().BeSameAs(BsonNull.Value);
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(BsonNullSerializer.Instance, null));
        }

        [Fact]
        public void BsonValueCSharpNullSerializer_should_declare_nullable_value_type_and_round_trip_CSharp_null()
        {
            // the serializer exists to round-trip C# null, so it derives from SerializerBase<TBsonValue?>; the wrapped serializer is non-null
            var openType = typeof(BsonValueCSharpNullSerializer<>);
            BaseTypeArgumentNullableFlag(openType).Should().Be(2);
            var type = typeof(BsonValueCSharpNullSerializer<BsonValue>);
            ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.Nullable);
            ConcreteSerializeValueState(type).Should().Be(NullabilityState.Nullable);
            Param(Constructor(type, typeof(IBsonSerializer<BsonValue>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var subclass in new[] { typeof(BsonValueCSharpNullArrayAndDocumentSerializer<BsonValue>), typeof(BsonValueCSharpNullArraySerializer<BsonValue>), typeof(BsonValueCSharpNullDocumentSerializer<BsonValue>) })
            {
                ConcreteDeserializeReturnState(subclass).Should().Be(NullabilityState.Nullable, subclass.Name);
                Param(Constructor(subclass, typeof(IBsonSerializer<BsonValue>)), 0).WriteState.Should().Be(NullabilityState.NotNull, subclass.Name);
            }

            // behavior: C# null is written as { _csharpnull : true } (not BSON null) and read back as C# null
            var csharpNull = new BsonDocument("_csharpnull", true);
            var valueSerializer = new BsonValueCSharpNullSerializer<BsonValue>(BsonValueSerializer.Instance);
            SerializeToValue(valueSerializer, null).Should().Be(csharpNull);
            DeserializeFromValue(valueSerializer, csharpNull).Should().BeNull();
            DeserializeFromValue(valueSerializer, new BsonDocument("$csharpnull", true)).Should().BeNull();
            DeserializeFromValue(valueSerializer, new BsonDocument("_csharpnull", false)).Should().Be(new BsonDocument("_csharpnull", false));
            SerializeToValue(valueSerializer, BsonNull.Value).Should().BeSameAs(BsonNull.Value);
            // BSON null is BsonNull.Value when the nominal type is BsonValue (or BsonNull), and C# null otherwise (legacy data)
            DeserializeFromValue(valueSerializer, BsonNull.Value).Should().BeSameAs(BsonNull.Value);
            var int32Serializer = new BsonValueCSharpNullSerializer<BsonInt32>(BsonInt32Serializer.Instance);
            DeserializeFromValue(int32Serializer, BsonNull.Value).Should().BeNull();
            SerializeToValue(int32Serializer, null).Should().Be(csharpNull);
            DeserializeFromValue(int32Serializer, new BsonInt32(1)).Should().Be(new BsonInt32(1));
            valueSerializer.Equals(null).Should().BeFalse();
            valueSerializer.Equals(new BsonValueCSharpNullSerializer<BsonValue>(BsonValueSerializer.Instance)).Should().BeTrue();

            // the wrapped serializer is non-null but unguarded: a null one is accepted and only fails when it is needed (unchanged)
            var unwrapped = new BsonValueCSharpNullSerializer<BsonValue>(null);
            SerializeToValue(unwrapped, null).Should().Be(csharpNull);
            Assert.Throws<NullReferenceException>(() => SerializeToValue(unwrapped, new BsonInt32(1)));
        }

        [Fact]
        public void BsonValue_serializers_TryGet_serialization_info_should_match_the_interfaces()
        {
            // same shape as IBsonArraySerializer/IBsonDocumentSerializer: [NotNullWhen(true)] out BsonSerializationInfo?, non-null memberName
            var itemTypes = new[]
            {
                typeof(BsonArraySerializer), typeof(BsonValueSerializer), typeof(BsonValueCSharpNullArrayAndDocumentSerializer<BsonValue>),
                typeof(BsonValueCSharpNullArraySerializer<BsonValue>)
            };
            foreach (var type in itemTypes)
            {
                var tryGetItem = Method(type, "TryGetItemSerializationInfo", typeof(BsonSerializationInfo).MakeByRefType());
                Param(tryGetItem, 0).ReadState.Should().Be(NullabilityState.Nullable, type.Name);
                Attribute<NotNullWhenAttribute>(tryGetItem.GetParameters()[0]).ReturnValue.Should().BeTrue();

                // behavior: always true, with a null element name
                ((IBsonArraySerializer)CreateBsonValueSerializer(type)).TryGetItemSerializationInfo(out var itemInfo).Should().BeTrue();
                itemInfo.ElementName.Should().BeNull();
                itemInfo.Serializer.Should().BeSameAs(BsonValueSerializer.Instance);
            }

            var memberTypes = new[]
            {
                typeof(BsonDocumentSerializer), typeof(BsonValueSerializer), typeof(RawBsonDocumentSerializer),
                typeof(BsonValueCSharpNullArrayAndDocumentSerializer<BsonValue>), typeof(BsonValueCSharpNullDocumentSerializer<BsonValue>)
            };
            foreach (var type in memberTypes)
            {
                var tryGetMember = Method(type, "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType());
                Param(tryGetMember, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(tryGetMember, 1).ReadState.Should().Be(NullabilityState.Nullable, type.Name);
                Attribute<NotNullWhenAttribute>(tryGetMember.GetParameters()[1]).ReturnValue.Should().BeTrue();

                // behavior: always true; a null memberName is not guarded (unchanged) and gives a null element name
                var serializer = (IBsonDocumentSerializer)CreateBsonValueSerializer(type);
                serializer.TryGetMemberSerializationInfo("x", out var memberInfo).Should().BeTrue();
                memberInfo.ElementName.Should().Be("x");
                memberInfo.Serializer.Should().BeSameAs(BsonValueSerializer.Instance);
                serializer.TryGetMemberSerializationInfo(null, out var nullNameInfo).Should().BeTrue();
                nullNameInfo.ElementName.Should().BeNull();
            }
        }

        private static IBsonSerializer CreateBsonValueSerializer(Type type) =>
            type.IsGenericType
                ? (IBsonSerializer)Activator.CreateInstance(type, BsonValueSerializer.Instance)
                : (IBsonSerializer)Activator.CreateInstance(type);

        [Fact]
        public void BsonDocumentSerializer_id_provider_should_match_IBsonIdProvider()
        {
            var type = typeof(BsonDocumentSerializer);
            var getDocumentId = type.GetMethod("GetDocumentId");
            var parameters = getDocumentId.GetParameters();
            Param(getDocumentId, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getDocumentId, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getDocumentId, 2).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(parameters[2]).ReturnValue.Should().BeTrue();
            Param(getDocumentId, 3).ReadState.Should().Be(NullabilityState.Nullable);
            var setDocumentId = type.GetMethod("SetDocumentId");
            Param(setDocumentId, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(setDocumentId, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: an _id with no registered id generator returns true with a null generator; a missing _id gives a null id
            var serializer = BsonDocumentSerializer.Instance;
            serializer.GetDocumentId(new BsonDocument("_id", 1), out var id, out var idNominalType, out var idGenerator).Should().BeTrue();
            id.Should().Be(new BsonInt32(1));
            idNominalType.Should().Be(typeof(BsonValue));
            idGenerator.Should().BeNull();
            serializer.GetDocumentId(new BsonDocument("_id", new BsonBinaryData(Guid.Empty, GuidRepresentation.Standard)), out _, out _, out var guidGenerator).Should().BeTrue();
            guidGenerator.Should().BeSameAs(BsonBinaryDataGuidGenerator.GetInstance(GuidRepresentation.Standard));
            serializer.GetDocumentId(new BsonDocument(), out var missingId, out _, out var missingIdGenerator).Should().BeTrue();
            missingId.Should().BeNull();
            missingIdGenerator.Should().BeSameAs(BsonObjectIdGenerator.Instance);
            Assert.Throws<NullReferenceException>(() => serializer.GetDocumentId(null, out _, out _, out _));
            Assert.Throws<ArgumentNullException>(() => serializer.SetDocumentId(null, 1)).ParamName.Should().Be("document");
            Assert.Throws<ArgumentNullException>(() => serializer.SetDocumentId(new BsonDocument(), null)).ParamName.Should().Be("id");
            var document = new BsonDocument("x", 1);
            serializer.SetDocumentId(document, 2);
            document.Should().Be(new BsonDocument { { "_id", 2 }, { "x", 1 } });
        }

        [Fact]
        public void Raw_and_lazy_document_serializers_should_handle_slices()
        {
            var bytes = new BsonDocument("x", 1).ToBson();

            // RawBsonDocument.Slice is non-null, so the slice is always written as is
            var raw = DeserializeFromValue(RawBsonDocumentSerializer.Instance, new RawBsonDocument(bytes));
            raw.Should().BeOfType<RawBsonDocument>();
            SerializeToValue(RawBsonDocumentSerializer.Instance, raw).Should().Be(new BsonDocument("x", 1));

            // LazyBsonDocument.Slice is IByteBuffer? (null once materialized); the serializer writes the slice while it is non-null.
            // The null-slice branch is not exercised here: it forwards to BsonDocumentSerializer, which dispatches back to this
            // serializer for the LazyBsonDocument actual type and recurses (pre-existing, unchanged)
            var serializer = new LazyBsonDocumentSerializer();
            var lazy = new LazyBsonDocument(bytes);
            lazy.Slice.Should().NotBeNull();
            SerializeToValue(serializer, lazy).Should().Be(new BsonDocument("x", 1));
            lazy.ElementCount.Should().Be(1);
            lazy.Slice.Should().BeNull();
            DeserializeFromValue(serializer, new BsonDocument("x", 1)).Should().Be(new BsonDocument("x", 1));
        }

        [Fact]
        public void PartiallyRawBsonDocumentSerializer_should_be_non_null()
        {
            var type = typeof(PartiallyRawBsonDocumentSerializer);
            var constructor = Constructor(type, typeof(string), typeof(IBsonSerializer));
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: constructor guards; Deserialize never returns null; Serialize is not supported
            Assert.Throws<ArgumentNullException>(() => new PartiallyRawBsonDocumentSerializer(null, RawBsonDocumentSerializer.Instance)).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => new PartiallyRawBsonDocumentSerializer("x", null)).ParamName.Should().Be("rawSerializer");
            var serializer = new PartiallyRawBsonDocumentSerializer("x", RawBsonDocumentSerializer.Instance);
            var document = DeserializeFromValue(serializer, new BsonDocument { { "x", new BsonDocument("y", 1) }, { "z", 2 } });
            document["x"].Should().BeOfType<RawBsonDocument>();
            document["z"].Should().Be(new BsonInt32(2));
            Assert.Throws<InvalidOperationException>(() => DeserializeFromValue(serializer, BsonNull.Value));
            Assert.Throws<NotSupportedException>(() => SerializeToValue(serializer, null));
            serializer.Equals(null).Should().BeFalse();
            serializer.Equals(new PartiallyRawBsonDocumentSerializer("x", RawBsonDocumentSerializer.Instance)).Should().BeTrue();

            // a raw serializer that returns C# null makes the document indexer throw (unchanged)
            var nullReturning = new PartiallyRawBsonDocumentSerializer("x", new BsonValueCSharpNullSerializer<BsonValue>(BsonValueSerializer.Instance));
            Assert.Throws<ArgumentNullException>(() => DeserializeFromValue(nullReturning, new BsonDocument("x", new BsonDocument("_csharpnull", true)))).ParamName.Should().Be("value");
        }

        // ---- polymorphic, wrapper, enum and class-map serializers ----

        public interface ITestShape
        {
            int X { get; set; }
        }

        public class TestShape : ITestShape
        {
            public int X { get; set; }
        }

        public class DerivedTestClass : BaseTestClass
        {
            public int Y { get; set; }
        }

        public struct TestStruct
        {
            public int X { get; set; }
        }

        public class TestBacked : BsonDocumentBackedClass
        {
            public TestBacked(BsonDocument backingDocument, IBsonDocumentSerializer serializer)
                : base(backingDocument, serializer)
            {
            }
        }

        private class TestBackedSerializer : BsonDocumentBackedClassSerializer<TestBacked>
        {
            public TestBackedSerializer()
            {
                RegisterMember("X", "x", Int32Serializer.Instance);
            }

            public void Register(string memberName, string elementName, IBsonSerializer serializer) => RegisterMember(memberName, elementName, serializer);

            protected override TestBacked CreateInstance(BsonDocument backingDocument) => new TestBacked(backingDocument, this);
        }

        // the open generic method whose name and parameter names match (for members whose parameter types involve the type parameters)
        private static MethodBase OpenMember(Type openType, string name, params string[] parameterNames)
        {
            var members = name == ".ctor"
                ? openType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Cast<MethodBase>()
                : openType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => m.Name == name);
            var member = members.SingleOrDefault(m => m.GetParameters().Select(p => p.Name).SequenceEqual(parameterNames));
            member.Should().NotBeNull($"{openType.Name}.{name}({string.Join(", ", parameterNames)}) should exist");
            return member;
        }

        // the TValue-typed members of a generic serializer that keeps a bare type parameter (decision 1): annotated, but not 'T?'
        private static void AssertBareTypeParameter(MethodInfo deserialize, ParameterInfo serializeValue)
        {
            if (deserialize != null)
            {
                Return(deserialize).ReadState.Should().NotBe(NullabilityState.Unknown, deserialize.DeclaringType.Name);
                IsAnnotatedNullable(deserialize.ReturnParameter).Should().BeFalse(deserialize.DeclaringType.Name);
            }
            if (serializeValue != null)
            {
                __context.Create(serializeValue).WriteState.Should().NotBe(NullabilityState.Unknown, serializeValue.Member.DeclaringType.Name);
                IsAnnotatedNullable(serializeValue).Should().BeFalse(serializeValue.Member.DeclaringType.Name);
            }
        }

        private static void AssertTryGetMemberShape(MethodBase tryGetMember)
        {
            Param(tryGetMember, 0).WriteState.Should().Be(NullabilityState.NotNull, tryGetMember.DeclaringType.Name);
            Param(tryGetMember, 1).ReadState.Should().Be(NullabilityState.Nullable, tryGetMember.DeclaringType.Name);
            Attribute<NotNullWhenAttribute>(tryGetMember.GetParameters()[1]).ReturnValue.Should().BeTrue();
        }

        private static void AssertTryGetItemShape(MethodBase tryGetItem)
        {
            Param(tryGetItem, 0).ReadState.Should().Be(NullabilityState.Nullable, tryGetItem.DeclaringType.Name);
            Attribute<NotNullWhenAttribute>(tryGetItem.GetParameters()[0]).ReturnValue.Should().BeTrue();
        }

        private static BsonValue SerializeToValueWithNominalType<T>(IBsonSerializer<T> serializer, T value, Type nominalType)
        {
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = nominalType }, value);
                writer.WriteEndDocument();
            }
            return document["v"];
        }

        [Fact]
        public void ObjectSerializer_should_declare_nullable_value_type()
        {
            // decision 1: ObjectSerializer maps BSON null <-> C# null itself, so it derives from ClassSerializerBase<object?>
            var type = typeof(ObjectSerializer);
            BaseTypeArgumentNullableFlag(type).Should().Be(2);
            ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Serialize", typeof(BsonSerializationContext), typeof(BsonSerializationArgs), typeof(object)), 2).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { "AllAllowedTypes", "DefaultAllowedTypes", "Instance", "NoAllowedTypes" })
            {
                __context.Create(type.GetProperty(name, BindingFlags.Public | BindingFlags.Static)).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            foreach (var name in new[] { "AllowedDeserializationTypes", "AllowedSerializationTypes", "DiscriminatorConvention" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            var constructor = Constructor(type, typeof(IDiscriminatorConvention), typeof(GuidRepresentation), typeof(Func<Type, bool>), typeof(Func<Type, bool>));
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 3).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, typeof(Func<Type, bool>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var withDiscriminatorConvention = Method(type, "WithDiscriminatorConvention", typeof(IDiscriminatorConvention));
            Param(withDiscriminatorConvention, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withDiscriminatorConvention).ReadState.Should().Be(NullabilityState.NotNull);
            var withAllowedTypes = Method(type, "WithAllowedTypes", typeof(Func<Type, bool>), typeof(Func<Type, bool>));
            Param(withAllowedTypes, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(withAllowedTypes, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withAllowedTypes).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: C# null <-> BSON null
            var serializer = ObjectSerializer.Instance;
            serializer.Should().BeSameAs(ObjectSerializer.Instance);
            AssertNullRoundTrip(serializer);
            DeserializeFromValue(serializer, new BsonInt32(1)).Should().Be(1);
            Assert.Throws<FormatException>(() => DeserializeFromValue(serializer, new BsonTimestamp(1)));

            // the constructors, With* methods and the allowed-types delegates reject null
            var convention = serializer.DiscriminatorConvention;
            convention.Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => new ObjectSerializer((Func<Type, bool>)null)).ParamName.Should().Be("allowedTypes");
            Assert.Throws<ArgumentNullException>(() => new ObjectSerializer(convention, GuidRepresentation.Standard, null, ObjectSerializer.AllAllowedTypes)).ParamName.Should().Be("allowedDeserializationTypes");
            Assert.Throws<ArgumentNullException>(() => new ObjectSerializer(convention, GuidRepresentation.Standard, ObjectSerializer.AllAllowedTypes, null)).ParamName.Should().Be("allowedSerializationTypes");
            Assert.Throws<ArgumentNullException>(() => serializer.WithDiscriminatorConvention(null)).ParamName.Should().Be("discriminatorConvention");
            Assert.Throws<ArgumentNullException>(() => serializer.WithAllowedTypes(null, ObjectSerializer.AllAllowedTypes)).ParamName.Should().Be("allowedDeserializationTypes");
            serializer.AllowedDeserializationTypes.Should().BeSameAs(ObjectSerializer.DefaultAllowedTypes);
            ObjectSerializer.AllAllowedTypes(typeof(TestShape)).Should().BeTrue();
            ObjectSerializer.NoAllowedTypes(typeof(int)).Should().BeFalse();
            ObjectSerializer.DefaultAllowedTypes(typeof(int[])).Should().BeTrue(); // array element type is checked recursively
            ObjectSerializer.DefaultAllowedTypes(typeof(TestShape[])).Should().BeFalse();
            ObjectSerializer.DefaultAllowedTypes(typeof(List<int?>)).Should().BeTrue();
            serializer.Equals(null).Should().BeFalse();
            serializer.Equals(new ObjectSerializer()).Should().BeTrue();

            // a discriminated value whose _v is BSON null deserializes to C# null
            var allowAll = new ObjectSerializer(ObjectSerializer.AllAllowedTypes);
            var discriminated = SerializeToValue<object>(allowAll, new TestShape { X = 1 });
            discriminated.AsBsonDocument.Contains("_t").Should().BeTrue();
            ((TestShape)DeserializeFromValue<object>(allowAll, discriminated)).X.Should().Be(1);
            DeserializeFromValue<object>(allowAll, new BsonDocument { { "_t", "System.String" }, { "_v", BsonNull.Value } }).Should().BeNull();
        }

        [Fact]
        public void NullableSerializer_should_be_non_null_and_round_trip_null()
        {
            // NullableSerializer<T> keeps SerializerBase<Nullable<T>> where T : struct; its serializers and factories are non-null
            var factory = typeof(NullableSerializer);
            var create = Method(factory, "Create", typeof(IBsonSerializer));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var property in factory.GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, property.Name);
                property.GetValue(null).Should().NotBeNull();
            }
            Property(typeof(INullableSerializer), "ValueSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            var type = typeof(NullableSerializer<int>);
            Param(Constructor(type, typeof(IBsonSerializer<int>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, typeof(IBsonSerializerRegistry)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, "ValueSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            var withSerializer = Method(type, "WithSerializer", typeof(IBsonSerializer<int>));
            Param(withSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: null <-> BSON null; the constructors and WithSerializer reject a null serializer
            var serializer = new NullableSerializer<int>(Int32Serializer.Instance);
            SerializeToValue<int?>(serializer, null).Should().Be(BsonNull.Value);
            DeserializeFromValue(serializer, BsonNull.Value).HasValue.Should().BeFalse();
            DeserializeFromValue(serializer, new BsonInt32(1)).Should().Be(1);
            Assert.Throws<ArgumentNullException>(() => new NullableSerializer<int>((IBsonSerializer<int>)null)).ParamName.Should().Be("serializer");
            Assert.Throws<ArgumentNullException>(() => new NullableSerializer<int>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            Assert.Throws<ArgumentNullException>(() => serializer.WithSerializer(null));
            serializer.WithSerializer(Int32Serializer.Instance).Should().BeSameAs(serializer);
            NullableSerializer.Create(Int32Serializer.Instance).Should().BeOfType<NullableSerializer<int>>();
            Assert.Throws<NullReferenceException>(() => NullableSerializer.Create(null)); // unchanged: no guard
            serializer.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void Wrapper_serializers_with_unconstrained_type_parameters_should_keep_them_bare()
        {
            // decision 1: a generic serializer's type argument carries its own nullability (<IFoo?> is legal for these), so the
            // TValue-typed members are annotated but not 'T?' even where the serializer maps null itself
            AssertBareTypeParameter(OpenMember(typeof(BsonClassMapSerializer<>), "Deserialize", "context", "args") as MethodInfo, OpenMember(typeof(BsonClassMapSerializer<>), "Serialize", "context", "args", "value").GetParameters()[2]);
            AssertBareTypeParameter(OpenMember(typeof(BsonClassMapSerializer<>), "DeserializeClass", "context") as MethodInfo, null);
            AssertBareTypeParameter(OpenMember(typeof(DiscriminatedInterfaceSerializer<>), "Deserialize", "context", "args") as MethodInfo, OpenMember(typeof(DiscriminatedInterfaceSerializer<>), "Serialize", "context", "args", "value").GetParameters()[2]);
            AssertBareTypeParameter(OpenMember(typeof(ImpliedImplementationInterfaceSerializer<,>), "Deserialize", "context", "args") as MethodInfo, OpenMember(typeof(ImpliedImplementationInterfaceSerializer<,>), "Serialize", "context", "args", "value").GetParameters()[2]);
            AssertBareTypeParameter(null, OpenMember(typeof(UndiscriminatedActualTypeSerializer<>), "Serialize", "context", "args", "value").GetParameters()[2]);
            AssertBareTypeParameter(OpenMember(typeof(DiscriminatedWrapperSerializer<>), "Deserialize", "context", "args") as MethodInfo, OpenMember(typeof(DiscriminatedWrapperSerializer<>), "Serialize", "context", "args", "value").GetParameters()[2]);
            AssertBareTypeParameter(OpenMember(typeof(DowncastingSerializer<,>), "Deserialize", "context", "args") as MethodInfo, OpenMember(typeof(DowncastingSerializer<,>), "Serialize", "context", "args", "value").GetParameters()[2]);
            AssertBareTypeParameter(OpenMember(typeof(ProjectingDeserializer<,>), "Deserialize", "context", "args") as MethodInfo, null);
            AssertBareTypeParameter(OpenMember(typeof(ElementAppendingSerializer<>), "Deserialize", "context", "args") as MethodInfo, OpenMember(typeof(ElementAppendingSerializer<>), "Serialize", "context", "args", "value").GetParameters()[2]);
            Property(typeof(UndiscriminatedActualTypeSerializer<object>), "Instance").ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: the null-mapping wrappers round-trip null with a non-null type argument (unchanged, the decision-1 cost)
            var undiscriminated = UndiscriminatedActualTypeSerializer<object>.Instance;
            undiscriminated.Should().NotBeNull();
            SerializeToValue(undiscriminated, null).Should().Be(BsonNull.Value);
            SerializeToValue<object>(undiscriminated, 1).Should().Be(new BsonInt32(1));
            Assert.Throws<NotSupportedException>(() => DeserializeFromValue(undiscriminated, BsonNull.Value));
            Param(Method(typeof(ProjectingDeserializer<int, string>), "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonClassMapSerializer_should_round_trip_null_and_match_the_interfaces()
        {
            var openType = typeof(BsonClassMapSerializer<>);
            Param(OpenMember(openType, ".ctor", "classMap"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var type = typeof(BsonClassMapSerializer<BaseTestClass>);
            Property(type, "DiscriminatorConvention").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            AssertTryGetMemberShape(Method(type, "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType()));
            // same shape as IBsonIdProvider (Task 1)
            var getDocumentId = type.GetMethod("GetDocumentId");
            Param(getDocumentId, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getDocumentId, 1).ReadState.Should().Be(NullabilityState.Nullable);
            getDocumentId.GetParameters()[1].GetCustomAttribute<NotNullWhenAttribute>().Should().BeNull();
            Param(getDocumentId, 2).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(getDocumentId.GetParameters()[2]).ReturnValue.Should().BeTrue();
            Param(getDocumentId, 3).ReadState.Should().Be(NullabilityState.Nullable);
            getDocumentId.GetParameters()[3].GetCustomAttribute<NotNullWhenAttribute>().Should().BeNull();
            var setDocumentId = type.GetMethod("SetDocumentId");
            Param(setDocumentId, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(setDocumentId, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: C# null <-> BSON null, and BSON null is default(TStruct) for a struct
            var serializer = new BsonClassMapSerializer<BaseTestClass>(BsonClassMap.LookupClassMap(typeof(BaseTestClass)));
            AssertNullRoundTrip(serializer);
            DeserializeFromValue(serializer, new BsonDocument("X", 1)).X.Should().Be(1);
            var structSerializer = new BsonClassMapSerializer<TestStruct>(BsonClassMap.LookupClassMap(typeof(TestStruct)));
            DeserializeFromValue(structSerializer, BsonNull.Value).Should().Be(default(TestStruct));
            using (var reader = new BsonDocumentReader(new BsonDocument("v", BsonNull.Value)))
            {
                reader.ReadStartDocument();
                reader.ReadName("v");
                Assert.Throws<FormatException>(() => serializer.DeserializeClass(BsonDeserializationContext.CreateRoot(reader)));
            }
            Assert.Throws<ArgumentNullException>(() => new BsonClassMapSerializer<BaseTestClass>(null)).ParamName.Should().Be("classMap");
            serializer.DiscriminatorConvention.Should().NotBeNull();
            serializer.IsDiscriminatorCompatibleWithObjectSerializer.Should().BeTrue();
            serializer.Equals(null).Should().BeFalse();

            // no Id member: false with null outs; SetDocumentId throws
            serializer.GetDocumentId(new BaseTestClass(), out var id, out var idNominalType, out var idGenerator).Should().BeFalse();
            id.Should().BeNull();
            idNominalType.Should().BeNull();
            idGenerator.Should().BeNull();
            Assert.Throws<InvalidOperationException>(() => serializer.SetDocumentId(new BaseTestClass(), 1));
            Assert.Throws<NullReferenceException>(() => serializer.SetDocumentId(null, 1)); // unchanged: no guard

            // the id is non-null in the interface but not guarded: a null id is set as is (unchanged)
            var idSerializer = (BsonClassMapSerializer<ClassWithStringId>)BsonSerializer.LookupSerializer<ClassWithStringId>();
            var document = new ClassWithStringId { Id = "a" };
            idSerializer.SetDocumentId(document, null);
            document.Id.Should().BeNull();
        }

        [Fact]
        public void Interface_serializers_should_round_trip_null()
        {
            var openType = typeof(DiscriminatedInterfaceSerializer<>);
            // the discriminator convention and object serializer default when null; the interface serializer is required
            Param(OpenMember(openType, ".ctor", "discriminatorConvention"), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var twoArgs = OpenMember(openType, ".ctor", "discriminatorConvention", "interfaceSerializer");
            Param(twoArgs, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(twoArgs, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var threeArgs = OpenMember(openType, ".ctor", "discriminatorConvention", "interfaceSerializer", "objectSerializer");
            Param(threeArgs, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(threeArgs, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(threeArgs, 2).WriteState.Should().Be(NullabilityState.Nullable);
            var type = typeof(DiscriminatedInterfaceSerializer<ITestShape>);
            Property(type, "InterfaceSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IDiscriminatedInterfaceSerializer), "InterfaceSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            AssertTryGetMemberShape(Method(type, "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType()));

            // behavior: a null convention falls back to the interface serializer's; null <-> BSON null; values are discriminated
            var serializer = new DiscriminatedInterfaceSerializer<ITestShape>((IDiscriminatorConvention)null);
            AssertNullRoundTrip(serializer);
            var bson = SerializeToValue<ITestShape>(serializer, new TestShape { X = 1 });
            bson.AsBsonDocument.Contains("_t").Should().BeTrue();
            DeserializeFromValue(serializer, bson).X.Should().Be(1);
            serializer.TryGetMemberSerializationInfo("X", out var info).Should().BeTrue();
            info.ElementName.Should().Be("X");
            serializer.TryGetMemberSerializationInfo("Missing", out var missing).Should().BeFalse();
            missing.Should().BeNull();
            serializer.Equals(null).Should().BeFalse();
            Assert.Throws<ArgumentException>(() => new DiscriminatedInterfaceSerializer<TestShape>());
            // the interface serializer is not guarded when a convention is given (unchanged); with neither, it is dereferenced
            var convention = BsonSerializer.LookupDiscriminatorConvention(typeof(ITestShape));
            new DiscriminatedInterfaceSerializer<ITestShape>(convention, (IBsonSerializer<ITestShape>)null).InterfaceSerializer.Should().BeNull();
            Assert.Throws<NullReferenceException>(() => new DiscriminatedInterfaceSerializer<ITestShape>((IDiscriminatorConvention)null, (IBsonSerializer<ITestShape>)null));

            var impliedOpenType = typeof(ImpliedImplementationInterfaceSerializer<,>);
            Param(OpenMember(impliedOpenType, ".ctor", "implementationSerializer"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(OpenMember(impliedOpenType, ".ctor", "serializerRegistry"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var impliedType = typeof(ImpliedImplementationInterfaceSerializer<IList<int>, List<int>>);
            foreach (var name in new[] { "ImplementationSerializer", "KeySerializer", "ValueSerializer" })
            {
                Property(impliedType, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Property(typeof(IImpliedImplementationInterfaceSerializer), "ImplementationSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            var withImplementationSerializer = Method(impliedType, "WithImplementationSerializer", typeof(IBsonSerializer<List<int>>));
            Param(withImplementationSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withImplementationSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            AssertTryGetItemShape(Method(impliedType, "TryGetItemSerializationInfo", typeof(BsonSerializationInfo).MakeByRefType()));
            AssertTryGetMemberShape(Method(impliedType, "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType()));
            Param(Method(impliedType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: null <-> BSON null; TryGet* forward or return false with null; the dictionary members throw for a list
            var implied = new ImpliedImplementationInterfaceSerializer<IList<int>, List<int>>();
            AssertNullRoundTrip(implied);
            DeserializeFromValue(implied, new BsonArray { 1, 2 }).Should().Equal(1, 2);
            implied.TryGetItemSerializationInfo(out var itemInfo).Should().BeTrue();
            itemInfo.Should().NotBeNull();
            implied.TryGetMemberSerializationInfo("X", out var memberInfo).Should().BeFalse();
            memberInfo.Should().BeNull();
            Assert.Throws<NotSupportedException>(() => implied.KeySerializer);
            Assert.Throws<NotSupportedException>(() => implied.ValueSerializer);
            Assert.Throws<ArgumentNullException>(() => new ImpliedImplementationInterfaceSerializer<IList<int>, List<int>>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            Assert.Throws<ArgumentNullException>(() => implied.WithImplementationSerializer(null)).ParamName.Should().Be("implementationSerializer");
            // the public implementationSerializer constructor does not guard (unchanged): the null surfaces lazily
            new ImpliedImplementationInterfaceSerializer<IList<int>, List<int>>((IBsonSerializer<List<int>>)null).ImplementationSerializer.Should().BeNull();
        }

        [Fact]
        public void SerializeAsNominalTypeSerializer_should_allow_a_nullable_type_argument_and_round_trip_null()
        {
            // TActualType's constraint is 'class?' (as ClassSerializerBase): the serializer writes BSON null for null itself
            var openType = typeof(SerializeAsNominalTypeSerializer<,>);
            GenericParameterNullableFlag(openType).Should().Be(2);
            AssertBareTypeParameter(null, OpenMember(openType, "Serialize", "context", "args", "value").GetParameters()[2]);
            Param(OpenMember(openType, ".ctor", "nominalTypeSerializer"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(OpenMember(openType, ".ctor", "serializerRegistry"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(SerializeAsNominalTypeSerializer<DerivedTestClass, BaseTestClass>), "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior
            var nominalSerializer = new CountingClassSerializer();
            var serializer = new SerializeAsNominalTypeSerializer<DerivedTestClass, BaseTestClass>(nominalSerializer);
            SerializeToValue(serializer, null).Should().Be(BsonNull.Value);
            SerializeToValue(serializer, new DerivedTestClass { X = 1, Y = 2 }).Should().Be(new BsonDocument("X", 1));
            nominalSerializer.SerializeValueCalls.Should().Be(1);
            Assert.Throws<NotSupportedException>(() => DeserializeFromValue(serializer, BsonNull.Value));
            Assert.Throws<ArgumentNullException>(() => new SerializeAsNominalTypeSerializer<DerivedTestClass, BaseTestClass>((IBsonSerializer<BaseTestClass>)null)).ParamName.Should().Be("nominalTypeSerializer");
            Assert.Throws<ArgumentNullException>(() => new SerializeAsNominalTypeSerializer<DerivedTestClass, BaseTestClass>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            serializer.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void DiscriminatedWrapperSerializer_should_be_non_null()
        {
            var openType = typeof(DiscriminatedWrapperSerializer<>);
            var constructor = OpenMember(openType, ".ctor", "discriminatorConvention", "wrappedSerializer");
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var type = typeof(DiscriminatedWrapperSerializer<object>);
            Param(Method(type, "IsPositionedAtDiscriminatedWrapper", typeof(BsonDeserializationContext)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: { _t, _v } round trip; a BSON null _v deserializes to C# null; C# null cannot be serialized (unchanged)
            var convention = BsonSerializer.LookupDiscriminatorConvention(typeof(object));
            var serializer = new DiscriminatedWrapperSerializer<object>(convention, UndiscriminatedActualTypeSerializer<object>.Instance);
            var bson = SerializeToValueWithNominalType<object>(serializer, new List<int> { 1 }, typeof(object)).AsBsonDocument;
            bson.Names.Should().Equal("_t", "_v");
            ((List<int>)DeserializeFromValue<object>(serializer, bson)).Should().Equal(1);
            DeserializeFromValue<object>(serializer, new BsonDocument { { "_t", bson["_t"] }, { "_v", BsonNull.Value } }).Should().BeNull();
            Assert.Throws<NullReferenceException>(() => SerializeToValue(serializer, null));
            using (var reader = new BsonDocumentReader(new BsonDocument("v", bson)))
            {
                reader.ReadStartDocument();
                reader.ReadName("v");
                serializer.IsPositionedAtDiscriminatedWrapper(BsonDeserializationContext.CreateRoot(reader)).Should().BeTrue();
            }
            Assert.Throws<NullReferenceException>(() => new DiscriminatedWrapperSerializer<object>(null, UndiscriminatedActualTypeSerializer<object>.Instance));
            serializer.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void Downcasting_projecting_and_element_appending_serializers_should_be_non_null()
        {
            var create = Method(typeof(DowncastingSerializer), "Create", typeof(Type), typeof(Type), typeof(IBsonSerializer));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(create, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(create, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "BaseType", "DerivedSerializer", "DerivedType" })
            {
                Property(typeof(IDowncastingSerializer), name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            var downcastingType = typeof(DowncastingSerializer<object, BsonDocument>);
            Param(Constructor(downcastingType, typeof(IBsonSerializer<BsonDocument>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(downcastingType, "DerivedSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            AssertTryGetItemShape(Method(downcastingType, "TryGetItemSerializationInfo", typeof(BsonSerializationInfo).MakeByRefType()));
            AssertTryGetMemberShape(Method(downcastingType, "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType()));
            Param(Method(downcastingType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: the derived serializer is required; TryGet* forward or throw; values (and null) pass through to it
            var downcasting = new DowncastingSerializer<object, BsonDocument>(BsonDocumentSerializer.Instance);
            Assert.Throws<ArgumentNullException>(() => new DowncastingSerializer<object, BsonDocument>(null)).ParamName.Should().Be("derivedSerializer");
            DowncastingSerializer.Create(typeof(object), typeof(BsonDocument), BsonDocumentSerializer.Instance).Should().BeOfType<DowncastingSerializer<object, BsonDocument>>();
            downcasting.TryGetMemberSerializationInfo("x", out var memberInfo).Should().BeTrue();
            memberInfo.ElementName.Should().Be("x");
            Assert.Throws<InvalidOperationException>(() => downcasting.TryGetItemSerializationInfo(out _));
            DeserializeFromValue(downcasting, new BsonDocument("x", 1)).Should().Be(new BsonDocument("x", 1));
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(downcasting, null)); // BsonDocumentSerializer rejects null
            downcasting.Equals(null).Should().BeFalse();

            // ProjectingDeserializer: the constructor parameters are non-null but not guarded (unchanged)
            var projectingConstructor = OpenMember(typeof(ProjectingDeserializer<,>), ".ctor", "fromSerializer", "projector");
            Param(projectingConstructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(projectingConstructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            DeserializeFromValue(new ProjectingDeserializer<int, string>(Int32Serializer.Instance, i => i.ToString()), new BsonInt32(1)).Should().Be("1");
            var unguarded = new ProjectingDeserializer<int, string>(null, null);
            Assert.Throws<NullReferenceException>(() => DeserializeFromValue(unguarded, new BsonInt32(1)));

            // ElementAppendingSerializer: the configurator may be null; the others are guarded
            var appendingConstructor = OpenMember(typeof(ElementAppendingSerializer<>), ".ctor", "documentSerializer", "elements", "writerSettingsConfigurator");
            Param(appendingConstructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(appendingConstructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(appendingConstructor, 2).WriteState.Should().Be(NullabilityState.Nullable);
            var appendingType = typeof(ElementAppendingSerializer<BsonDocument>);
            Property(appendingType, "ValueType").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(appendingType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(NonPublicMethod(appendingType, "MongoDB.Bson.Serialization.IBsonSerializer.Deserialize")).ReadState.Should().Be(NullabilityState.Nullable);
            Param(NonPublicMethod(appendingType, "MongoDB.Bson.Serialization.IBsonSerializer.Serialize"), 2).WriteState.Should().Be(NullabilityState.Nullable);

            var appending = new ElementAppendingSerializer<BsonDocument>(BsonDocumentSerializer.Instance, new[] { new BsonElement("b", 2) });
            SerializeToValue(appending, new BsonDocument("a", 1)).Should().Be(new BsonDocument { { "a", 1 }, { "b", 2 } });
            Assert.Throws<NotSupportedException>(() => DeserializeFromValue(appending, new BsonDocument()));
            Assert.Throws<ArgumentNullException>(() => new ElementAppendingSerializer<BsonDocument>(null, new BsonElement[0])).ParamName.Should().Be("documentSerializer");
            Assert.Throws<ArgumentNullException>(() => new ElementAppendingSerializer<BsonDocument>(BsonDocumentSerializer.Instance, null)).ParamName.Should().Be("elements");
            appending.Equals(null).Should().BeFalse();
            appending.Equals(new ElementAppendingSerializer<BsonDocument>(BsonDocumentSerializer.Instance, new[] { new BsonElement("b", 2) }, null)).Should().BeTrue();
        }

        [Fact]
        public void BsonDocumentBackedClassSerializer_should_round_trip_null_without_calling_the_hooks()
        {
            var openType = typeof(BsonDocumentBackedClassSerializer<>);
            AssertTryGetMemberShape(OpenMember(openType, "TryGetMemberSerializationInfo", "memberName", "serializationInfo"));
            var registerMember = OpenMember(openType, "RegisterMember", "memberName", "elementName", "serializer");
            Param(registerMember, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(registerMember, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(registerMember, 2).WriteState.Should().Be(NullabilityState.NotNull);
            var createInstance = OpenMember(openType, "CreateInstance", "backingDocument");
            Param(createInstance, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Attribute<NotNullAttribute>(((MethodInfo)createInstance).ReturnParameter);
            Param(OpenMember(openType, "Equals", "obj"), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: null <-> BSON null (ClassSerializerBase); documents round-trip through CreateInstance; RegisterMember guards
            var serializer = new TestBackedSerializer();
            AssertNullRoundTrip(serializer);
            var backed = DeserializeFromValue(serializer, new BsonDocument("x", 1));
            backed.Should().BeOfType<TestBacked>();
            SerializeToValue(serializer, backed).Should().Be(new BsonDocument("x", 1));
            serializer.TryGetMemberSerializationInfo("X", out var info).Should().BeTrue();
            info.ElementName.Should().Be("x");
            serializer.TryGetMemberSerializationInfo("Y", out var missing).Should().BeFalse();
            missing.Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => serializer.Register(null, "y", Int32Serializer.Instance)).ParamName.Should().Be("memberName");
            Assert.Throws<ArgumentNullException>(() => serializer.Register("Y", null, Int32Serializer.Instance)).ParamName.Should().Be("elementName");
            Assert.Throws<ArgumentNullException>(() => serializer.Register("Y", "y", null)).ParamName.Should().Be("serializer");
            serializer.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void BsonDocumentWrapperSerializer_should_reject_null_and_not_deserialize()
        {
            var type = typeof(BsonDocumentWrapperSerializer);
            Property(type, "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.NotNull);

            // behavior
            BsonDocumentWrapperSerializer.Instance.Should().NotBeNull();
            SerializeToValue(BsonDocumentWrapperSerializer.Instance, new BsonDocumentWrapper(new BaseTestClass { X = 1 })).Should().Be(new BsonDocument("X", 1));
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(BsonDocumentWrapperSerializer.Instance, null));
            Assert.Throws<NotSupportedException>(() => DeserializeFromValue(BsonDocumentWrapperSerializer.Instance, new BsonDocument()));
        }

        [Fact]
        public void Dynamic_document_serializers_should_carry_null_values()
        {
            // the base maps BSON null <-> C# null itself: its constraint is 'class?' and ExpandoObjectSerializer declares <ExpandoObject?>;
            // the hooks never see a null document, and member values may be null (BSON null round-trips)
            var openType = typeof(DynamicDocumentBaseSerializer<>);
            GenericParameterNullableFlag(openType).Should().Be(2);
            AssertBareTypeParameter(OpenMember(openType, "Deserialize", "context", "args") as MethodInfo, OpenMember(openType, "Serialize", "context", "args", "value").GetParameters()[2]);
            Attribute<NotNullAttribute>(((MethodInfo)OpenMember(openType, "CreateDocument")).ReturnParameter);
            var setValueForMember = OpenMember(openType, "SetValueForMember", "document", "memberName", "value");
            Attribute<DisallowNullAttribute>(setValueForMember.GetParameters()[0]);
            Param(setValueForMember, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(setValueForMember, 2).WriteState.Should().Be(NullabilityState.Nullable);
            var tryGetValueForMember = OpenMember(openType, "TryGetValueForMember", "document", "memberName", "value");
            Attribute<DisallowNullAttribute>(tryGetValueForMember.GetParameters()[0]);
            Param(tryGetValueForMember, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(tryGetValueForMember, 2).ReadState.Should().Be(NullabilityState.Nullable);
            tryGetValueForMember.GetParameters()[2].GetCustomAttribute<NotNullWhenAttribute>().Should().BeNull(); // a member's value may be null
            Param(OpenMember(openType, "ConfigureDeserializationContext", "builder"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(OpenMember(openType, "ConfigureSerializationContext", "builder"), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var type = typeof(ExpandoObjectSerializer);
            BaseTypeArgumentNullableFlag(type).Should().Be(2);
            ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.Nullable);
            ConcreteSerializeValueState(type).Should().Be(NullabilityState.Nullable);
            Return(NonPublicMethod(type, "CreateDocument")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(NonPublicMethod(type, "SetValueForMember"), 2).WriteState.Should().Be(NullabilityState.Nullable);
            Param(NonPublicMethod(type, "TryGetValueForMember"), 2).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior: null <-> BSON null; null member values and array items round-trip
            var serializer = new ExpandoObjectSerializer();
            AssertNullRoundTrip(serializer);
            var bson = new BsonDocument { { "a", BsonNull.Value }, { "b", new BsonArray { 1, BsonNull.Value } }, { "c", new BsonDocument("d", BsonNull.Value) } };
            var expando = (IDictionary<string, object>)DeserializeFromValue(serializer, bson);
            expando["a"].Should().BeNull();
            ((List<object>)expando["b"]).Should().Equal(1, null);
            ((IDictionary<string, object>)expando["c"])["d"].Should().BeNull();
            SerializeToValue(serializer, (System.Dynamic.ExpandoObject)expando).Should().Be(bson);
            Assert.Throws<FormatException>(() => DeserializeFromValue(serializer, new BsonInt32(1)));
        }

        [Fact]
        public void EnumSerializer_should_be_non_null_and_reject_null()
        {
            var create = Method(typeof(EnumSerializer), "Create", typeof(Type));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            var type = typeof(EnumSerializer<DayOfWeek>);
            Return(Method(type, "WithRepresentation", typeof(BsonType))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: a struct serializer (TEnum : struct, Enum): null is rejected both ways (unchanged)
            var serializer = new EnumSerializer<DayOfWeek>(BsonType.String);
            SerializeToValue(serializer, DayOfWeek.Monday).Should().Be(new BsonString("Monday"));
            DeserializeFromValue(serializer, new BsonString("monday")).Should().Be(DayOfWeek.Monday);
            Assert.Throws<FormatException>(() => DeserializeFromValue(serializer, BsonNull.Value));
            Assert.Throws<NullReferenceException>(() => SerializeToValueUntyped(serializer, null));
            EnumSerializer.Create(typeof(DayOfWeek)).Should().BeOfType<EnumSerializer<DayOfWeek>>();
            Assert.Throws<ArgumentException>(() => EnumSerializer.Create(typeof(int)));
            Assert.Throws<NullReferenceException>(() => EnumSerializer.Create(null)); // unchanged: no guard
            serializer.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void KeyValuePairSerializer_should_be_non_null_and_carry_null_values()
        {
            var create = Method(typeof(KeyValuePairSerializer), "Create", typeof(BsonType), typeof(IBsonSerializer), typeof(IBsonSerializer));
            Param(create, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(create, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            var type = typeof(KeyValuePairSerializer<string, string>);
            var constructor = Constructor(type, typeof(BsonType), typeof(IBsonSerializer<string>), typeof(IBsonSerializer<string>));
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, typeof(BsonType), typeof(IBsonSerializerRegistry)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, "KeySerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "ValueSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            AssertTryGetMemberShape(Method(type, "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType()));
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: a null key/value round-trips in both representations; "k" and "v" are both required in the document form
            foreach (var representation in new[] { BsonType.Document, BsonType.Array })
            {
                var serializer = new KeyValuePairSerializer<string, string>(representation, StringSerializer.Instance, StringSerializer.Instance);
                var pair = new KeyValuePair<string, string>("a", null);
                DeserializeFromValue(serializer, SerializeToValue(serializer, pair)).Should().Be(pair);
            }
            var documentSerializer = new KeyValuePairSerializer<string, string>();
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(documentSerializer, new BsonDocument("k", "a")));
            Assert.Throws<FormatException>(() => DeserializeFromValue(documentSerializer, BsonNull.Value));
            documentSerializer.TryGetMemberSerializationInfo("Key", out var keyInfo).Should().BeTrue();
            keyInfo.ElementName.Should().Be("k");
            documentSerializer.TryGetMemberSerializationInfo("Other", out var otherInfo).Should().BeFalse();
            otherInfo.Should().BeNull();
            new KeyValuePairSerializer<string, string>(BsonType.Array).TryGetMemberSerializationInfo("Key", out var arrayInfo).Should().BeFalse();
            arrayInfo.Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => new KeyValuePairSerializer<string, string>(BsonType.Document, null, StringSerializer.Instance)).ParamName.Should().Be("keySerializer");
            Assert.Throws<ArgumentNullException>(() => new KeyValuePairSerializer<string, string>(BsonType.Document, (IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            KeyValuePairSerializer.Create(BsonType.Document, StringSerializer.Instance, Int32Serializer.Instance).Should().BeOfType<KeyValuePairSerializer<string, int>>();
            documentSerializer.Equals(null).Should().BeFalse();
        }

        // ---- collection serializers ----

        public class TestReadOnlyCollection : ReadOnlyCollection<string>
        {
            public TestReadOnlyCollection(IList<string> list)
                : base(list)
            {
            }
        }

        // no single-argument constructor, so EnumerableInterfaceImplementerSerializer<TValue, TItem> falls back to Add
        public class TestAddOnlyCollection : IEnumerable<string>
        {
            private readonly List<string> _items = new List<string>();

            public void Add(string item) => _items.Add(item);

            public IEnumerator<string> GetEnumerator() => _items.GetEnumerator();

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // the nullability the compiler recorded for a generic type parameter (2 = nullable, e.g. 'class?' or unconstrained;
        // 1 = non-nullable, e.g. 'class' or 'notnull'): its own NullableAttribute, else the declaring type's NullableContextAttribute
        private static byte? GenericParameterFlag(Type openGenericType, int index)
        {
            var attribute =
                openGenericType.GetGenericArguments()[index].CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute") ??
                openGenericType.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableContextAttribute");
            if (attribute == null)
            {
                return null;
            }

            var argument = attribute.ConstructorArguments[0];
            return argument.Value is byte b
                ? b
                : (byte)((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).First().Value;
        }

        private static void AssertUntypedNullRoundTrip(IBsonSerializer serializer)
        {
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), new BsonSerializationArgs { NominalType = serializer.ValueType }, null);
                writer.WriteEndDocument();
            }
            document["v"].Should().Be(BsonNull.Value, serializer.GetType().Name);
            DeserializeFromValueUntyped(serializer, BsonNull.Value).Should().BeNull(serializer.GetType().Name);
        }

        // the hooks every enumerable base declares: the base filters null before EnumerateItemsInSerializationOrder and
        // FinalizeResult always produces a value (decision 3, as ClassSerializerBase's DeserializeValue/SerializeValue)
        private static void AssertEnumerableHooks(Type openType)
        {
            var enumerate = NonPublicMethod(openType, "EnumerateItemsInSerializationOrder");
            Attribute<DisallowNullAttribute>(enumerate.GetParameters()[0]);
            Return(enumerate).ReadState.Should().Be(NullabilityState.NotNull, openType.Name);
            var finalizeResult = NonPublicMethod(openType, "FinalizeResult");
            Attribute<NotNullAttribute>(finalizeResult.ReturnParameter);
            Param(finalizeResult, 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
            Return(NonPublicMethod(openType, "CreateAccumulator")).ReadState.Should().Be(NullabilityState.NotNull, openType.Name);
            Param(NonPublicMethod(openType, "AddItem"), 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
            // TValue's nullability is recorded on its (interface) constraint, which NullabilityInfoContext reports as Unknown for
            // TValue-typed members, so check the non-generic parameters' state and that no 'TValue?' was written
            var deserialize = (MethodInfo)OpenMember(openType, "Deserialize", "context", "args");
            var serialize = OpenMember(openType, "Serialize", "context", "args", "value");
            Param(deserialize, 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
            IsAnnotatedNullable(deserialize.ReturnParameter).Should().BeFalse(openType.Name);
            IsAnnotatedNullable(serialize.GetParameters()[2]).Should().BeFalse(openType.Name);
            Param(OpenMember(openType, "Equals", "obj"), 0).WriteState.Should().Be(NullabilityState.Nullable, openType.Name);
            AssertTryGetItemShape(OpenMember(openType, "TryGetItemSerializationInfo", "serializationInfo"));
            Param(OpenMember(openType, ".ctor", "itemSerializer"), 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
            Param(OpenMember(openType, ".ctor", "serializerRegistry"), 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
        }

        [Fact]
        public void EnumerableSerializerBase_should_be_nullable_inclusive_with_items_carrying_their_own_nullability()
        {
            AssertEnumerableHooks(typeof(EnumerableSerializerBase<>));
            AssertEnumerableHooks(typeof(EnumerableSerializerBase<,>));
            // untyped items may be null (the item serializer is typically ObjectSerializer); typed items are TItem, never 'TItem?'
            Param(NonPublicMethod(typeof(EnumerableSerializerBase<>), "AddItem"), 1).WriteState.Should().Be(NullabilityState.Nullable);
            var addItem = NonPublicMethod(typeof(EnumerableSerializerBase<,>), "AddItem");
            Param(addItem, 1).WriteState.Should().NotBe(NullabilityState.Unknown);
            IsAnnotatedNullable(addItem.GetParameters()[1]).Should().BeFalse();
            Property(typeof(ArraySerializer<string>), "ItemSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(QueueSerializer), "ItemSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            // the interface-implementer bases repeat the hook attributes on their overrides
            Attribute<DisallowNullAttribute>(NonPublicMethod(typeof(EnumerableInterfaceImplementerSerializerBase<>), "EnumerateItemsInSerializationOrder").GetParameters()[0]);
            Attribute<NotNullAttribute>(NonPublicMethod(typeof(EnumerableInterfaceImplementerSerializerBase<,>), "FinalizeResult").ReturnParameter);
            Param(NonPublicMethod(typeof(EnumerableInterfaceImplementerSerializerBase<>), "AddItem"), 1).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: C# null <-> BSON null; null items round-trip; the child serializer guards are unchanged
            var arraySerializer = new ArraySerializer<string>();
            AssertNullRoundTrip(arraySerializer);
            var array = new[] { "a", null };
            SerializeToValue(arraySerializer, array).Should().Be(new BsonArray { "a", BsonNull.Value });
            DeserializeFromValue(arraySerializer, new BsonArray { "a", BsonNull.Value }).Should().Equal("a", null);
            arraySerializer.ItemSerializer.Should().NotBeNull();
            arraySerializer.TryGetItemSerializationInfo(out var itemInfo).Should().BeTrue();
            itemInfo.ElementName.Should().BeNull();
            itemInfo.Serializer.Should().BeSameAs(arraySerializer.ItemSerializer);
            Assert.Throws<ArgumentNullException>(() => new ArraySerializer<string>((IBsonSerializer<string>)null)).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => new ArraySerializer<string>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            Assert.Throws<ArgumentNullException>(() => arraySerializer.WithItemSerializer(null)).ParamName.Should().Be("itemSerializer");
            arraySerializer.Equals(null).Should().BeFalse();
            arraySerializer.Equals(new ArraySerializer<string>()).Should().BeTrue();

            var queueSerializer = new QueueSerializer();
            var queue = DeserializeFromValue(queueSerializer, new BsonArray { 1, BsonNull.Value });
            queue.ToArray().Should().Equal(1, null);
            SerializeToValue(queueSerializer, queue).Should().Be(new BsonArray { 1, BsonNull.Value });
            Assert.Throws<ArgumentNullException>(() => new QueueSerializer((IBsonSerializer)null)).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => new QueueSerializer((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");

            // a value-type TValue rejects BSON null before the null return is reached
            Assert.Throws<FormatException>(() => DeserializeFromValue(new ImmutableArraySerializer<int>(), BsonNull.Value));
            DeserializeFromValue(new ImmutableArraySerializer<int>(), new BsonArray { 1 }).Should().Equal(1);
            Assert.Throws<FormatException>(() => DeserializeFromValue(arraySerializer, new BsonInt32(1)));
        }

        [Fact]
        public void Fixed_type_collection_serializers_should_declare_nullable_value_type()
        {
            // decision 1: these map BSON null <-> C# null for a fixed (non caller-chosen) collection type, so each declares <T?>
            var types = new[]
            {
                typeof(ArraySerializer<int>), typeof(QueueSerializer), typeof(QueueSerializer<int>), typeof(StackSerializer), typeof(StackSerializer<int>),
                typeof(ReadOnlyCollectionSerializer<int>), typeof(ImmutableListSerializer<int>), typeof(ImmutableHashSetSerializer<int>),
                typeof(ImmutableQueueSerializer<int>), typeof(ImmutableSortedSetSerializer<int>), typeof(ImmutableStackSerializer<int>),
                typeof(ImmutableDictionarySerializer<string, int>), typeof(ImmutableSortedDictionarySerializer<string, int>),
                typeof(ByteArraySerializer), typeof(BitArraySerializer), typeof(TwoDimensionalArraySerializer<int>), typeof(ThreeDimensionalArraySerializer<int>)
            };
            foreach (var type in types)
            {
                ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.Nullable, type.Name);
                ConcreteSerializeValueState(type).Should().Be(NullabilityState.Nullable, type.Name);

                // behavior: C# null -> BSON null -> C# null
                AssertUntypedNullRoundTrip((IBsonSerializer)Activator.CreateInstance(type));
            }
            // ImmutableArray<T> is a struct: no '?', and BSON null is rejected
            ConcreteDeserializeReturnState(typeof(ImmutableArraySerializer<int>)).Should().Be(NullabilityState.NotNull);

            // the element types still carry their own nullability: null items round-trip
            DeserializeFromValue(new StackSerializer<string>(), new BsonArray { "a", BsonNull.Value }).Should().Equal(null, "a");
            SerializeToValue(new StackSerializer<string>(), new Stack<string>(new[] { "a", null })).Should().Be(new BsonArray { "a", BsonNull.Value });
            DeserializeFromValue(new ReadOnlyCollectionSerializer<string>(), new BsonArray { BsonNull.Value }).Should().Equal(new string[] { null });
            DeserializeFromValue(new ImmutableListSerializer<string>(), new BsonArray { BsonNull.Value }).Should().Equal(new string[] { null });
            var stackOfNull = DeserializeFromValue(new ImmutableStackSerializer<string>(), new BsonArray { "a", BsonNull.Value });
            SerializeToValue(new ImmutableStackSerializer<string>(), stackOfNull).Should().Be(new BsonArray { "a", BsonNull.Value });
        }

        [Fact]
        public void Caller_chosen_collection_serializers_should_keep_a_bare_type_parameter()
        {
            // decision 1 / Task 6 ruling: the caller chooses the collection type and may write <List<int>?, int>; the class?
            // constraints are loosened so that the type argument can carry '?'
            foreach (var openType in new[]
            {
                typeof(DictionarySerializerBase<>), typeof(DictionarySerializerBase<,,>), typeof(DictionaryInterfaceImplementerSerializer<>),
                typeof(DictionaryInterfaceImplementerSerializer<,,>), typeof(ReadOnlyDictionaryInterfaceImplementerSerializer<,,>),
                typeof(IEnumerableDeserializingAsCollectionSerializer<,,>)
            })
            {
                GenericParameterFlag(openType, 0).Should().Be(2, openType.Name);
            }
            var deserializingAsCollection = typeof(IEnumerableDeserializingAsCollectionSerializer<,,>);
            AssertBareTypeParameter(OpenMember(deserializingAsCollection, "Deserialize", "context", "args") as MethodInfo, OpenMember(deserializingAsCollection, "Serialize", "context", "args", "value").GetParameters()[2]);
            Property(typeof(IEnumerableDeserializingAsCollectionSerializer<IEnumerable<int>, int, List<int>>), "ItemSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            AssertTryGetItemShape(OpenMember(deserializingAsCollection, "TryGetItemSerializationInfo", "serializationInfo"));
            Param(OpenMember(deserializingAsCollection, ".ctor", "itemSerializer"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(OpenMember(deserializingAsCollection, ".ctor", "serializerRegistry"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(OpenMember(deserializingAsCollection, "Equals", "obj"), 0).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var openType in new[] { typeof(EnumerableInterfaceImplementerSerializer<>), typeof(EnumerableInterfaceImplementerSerializer<,>) })
            {
                var withItemSerializer = OpenMember(openType, "WithItemSerializer", "itemSerializer");
                Param(withItemSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
                Return((MethodInfo)withItemSerializer).ReadState.Should().Be(NullabilityState.NotNull, openType.Name);
            }
            Attribute<NotNullAttribute>(NonPublicMethod(typeof(ReadOnlyCollectionSubclassSerializer<,>), "FinalizeResult").ReturnParameter);

            // behavior: the base maps null <-> BSON null whatever the type argument; items and null items round-trip
            var listSerializer = new EnumerableInterfaceImplementerSerializer<List<string>, string>();
            AssertNullRoundTrip(listSerializer);
            DeserializeFromValue(listSerializer, new BsonArray { "a", BsonNull.Value }).Should().Equal("a", null);
            Assert.Throws<ArgumentNullException>(() => new EnumerableInterfaceImplementerSerializer<List<string>, string>((IBsonSerializer<string>)null)).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => listSerializer.WithItemSerializer(null)).ParamName.Should().Be("itemSerializer");
            // FinalizeResult's no-argument-constructor-and-Add path passes null items to Add
            var addOnly = DeserializeFromValue(new EnumerableInterfaceImplementerSerializer<TestAddOnlyCollection, string>(), new BsonArray { "a", BsonNull.Value });
            addOnly.Should().Equal("a", null);
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(new EnumerableInterfaceImplementerSerializer<IEnumerable<string>, string>(), new BsonArray()));

            var arrayListSerializer = new EnumerableInterfaceImplementerSerializer<ArrayList>();
            AssertNullRoundTrip(arrayListSerializer);
            DeserializeFromValue(arrayListSerializer, new BsonArray { 1, BsonNull.Value }).Cast<object>().Should().Equal(1, null);
            Assert.Throws<ArgumentNullException>(() => new EnumerableInterfaceImplementerSerializer<ArrayList>((IBsonSerializer)null)).ParamName.Should().Be("itemSerializer");

            var subclassSerializer = new ReadOnlyCollectionSubclassSerializer<TestReadOnlyCollection, string>();
            AssertNullRoundTrip(subclassSerializer);
            var subclass = DeserializeFromValue(subclassSerializer, new BsonArray { "a", BsonNull.Value });
            subclass.Should().BeOfType<TestReadOnlyCollection>().Which.Should().Equal("a", null);

            var asCollection = new IEnumerableDeserializingAsCollectionSerializer<IEnumerable<string>, string, List<string>>();
            AssertNullRoundTrip(asCollection);
            DeserializeFromValue(asCollection, new BsonArray { "a", BsonNull.Value }).Should().BeOfType<List<string>>().Which.Should().Equal("a", null);
            asCollection.TryGetItemSerializationInfo(out var info).Should().BeTrue();
            info.Serializer.Should().BeSameAs(asCollection.ItemSerializer);
            Assert.Throws<ArgumentNullException>(() => new IEnumerableDeserializingAsCollectionSerializer<IEnumerable<string>, string, List<string>>((IBsonSerializer<string>)null)).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => new IEnumerableDeserializingAsCollectionSerializer<IEnumerable<string>, string, List<string>>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            Assert.Throws<ArgumentException>(() => new IEnumerableDeserializingAsCollectionSerializer<List<string>, string, List<string>>());
            asCollection.Equals(null).Should().BeFalse();
        }

        [Fact]
        public void Dictionary_serializers_should_match_the_interfaces_and_carry_null_values()
        {
            // non-generic base: key/value serializers are untyped and non-null (the public constructor does not guard them)
            var openType = typeof(DictionarySerializerBase<>);
            AssertTryGetMemberShape(OpenMember(openType, "TryGetMemberSerializationInfo", "memberName", "serializationInfo"));
            var constructor = OpenMember(openType, ".ctor", "dictionaryRepresentation", "keySerializer", "valueSerializer");
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Attribute<NotNullAttribute>(((MethodInfo)OpenMember(openType, "CreateInstance")).ReturnParameter);
            Attribute<NotNullAttribute>(NonPublicMethod(openType, "DeserializeValue").ReturnParameter);
            Attribute<DisallowNullAttribute>(NonPublicMethod(openType, "SerializeValue").GetParameters()[2]);
            Param(OpenMember(openType, "Equals", "obj"), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var hashtableType = typeof(DictionaryInterfaceImplementerSerializer<Hashtable>);
            Property(hashtableType, "KeySerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(hashtableType, "ValueSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var method in hashtableType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.StartsWith("With")))
            {
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
                foreach (var parameter in method.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name}({parameter.Name})");
                }
            }

            // generic base: key/value nullability flows from TKey/TValue (unconstrained); the serializers are guarded
            var genericOpenType = typeof(DictionarySerializerBase<,,>);
            GenericParameterFlag(genericOpenType, 1).Should().Be(2);
            GenericParameterFlag(genericOpenType, 2).Should().Be(2);
            GenericParameterFlag(typeof(DictionaryInterfaceImplementerSerializer<,,>), 1).Should().Be(2);
            AssertTryGetItemShape(OpenMember(genericOpenType, "TryGetItemSerializationInfo", "serializationInfo"));
            AssertTryGetMemberShape(OpenMember(genericOpenType, "TryGetMemberSerializationInfo", "memberName", "serializationInfo"));
            var genericConstructor = OpenMember(genericOpenType, ".ctor", "dictionaryRepresentation", "keySerializer", "valueSerializer");
            Param(genericConstructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(genericConstructor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(OpenMember(genericOpenType, ".ctor", "dictionaryRepresentation", "serializerRegistry"), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return((MethodInfo)OpenMember(genericOpenType, "CreateAccumulator")).ReadState.Should().Be(NullabilityState.NotNull);
            var finalizeAccumulator = (MethodInfo)OpenMember(genericOpenType, "FinalizeAccumulator", "accumulator");
            Attribute<NotNullAttribute>(finalizeAccumulator.ReturnParameter);
            Param(finalizeAccumulator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Attribute<NotNullAttribute>(NonPublicMethod(genericOpenType, "DeserializeValue").ReturnParameter);
            Attribute<DisallowNullAttribute>(NonPublicMethod(genericOpenType, "SerializeValue").GetParameters()[2]);
            var dictionaryType = typeof(DictionaryInterfaceImplementerSerializer<Dictionary<string, string>, string, string>);
            Property(dictionaryType, "KeySerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Property(dictionaryType, "ValueSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(dictionaryType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var type in new[] { dictionaryType, typeof(ReadOnlyDictionaryInterfaceImplementerSerializer<ReadOnlyDictionary<string, string>, string, string>) })
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.StartsWith("With")))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
                }
            }
            // a Dictionary<TKey, TValue> accumulator / ImmutableDictionary requires non-null keys (BCL 'notnull' constraint)
            GenericParameterFlag(typeof(ReadOnlyDictionaryInterfaceImplementerSerializer<,,>), 1).Should().Be(1);
            GenericParameterFlag(typeof(ImmutableDictionarySerializer<,>), 0).Should().Be(1);
            GenericParameterFlag(typeof(ImmutableSortedDictionarySerializer<,>), 0).Should().Be(1);
            Attribute<NotNullAttribute>(NonPublicMethod(typeof(ReadOnlyDictionaryInterfaceImplementerSerializer<,,>), "FinalizeAccumulator").ReturnParameter);

            // behavior (non-generic): null <-> BSON null; null values round-trip; a null key reaches Hashtable.Add, which rejects it
            var hashtableSerializer = new DictionaryInterfaceImplementerSerializer<Hashtable>();
            AssertNullRoundTrip(hashtableSerializer);
            var hashtable = DeserializeFromValue(hashtableSerializer, new BsonDocument("a", BsonNull.Value));
            hashtable.Contains("a").Should().BeTrue();
            hashtable["a"].Should().BeNull();
            SerializeToValue(hashtableSerializer, hashtable).Should().Be(new BsonDocument("a", BsonNull.Value));
            var arrayOfArrays = new DictionaryInterfaceImplementerSerializer<Hashtable>(DictionaryRepresentation.ArrayOfArrays);
            DeserializeFromValue(arrayOfArrays, new BsonArray { new BsonArray { "a", BsonNull.Value } })["a"].Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => DeserializeFromValue(arrayOfArrays, new BsonArray { new BsonArray { BsonNull.Value, 1 } }));
            var arrayOfDocuments = new DictionaryInterfaceImplementerSerializer<Hashtable>(DictionaryRepresentation.ArrayOfDocuments);
            Assert.Throws<ArgumentNullException>(() => DeserializeFromValue(arrayOfDocuments, new BsonArray { new BsonDocument { { "k", BsonNull.Value }, { "v", 1 } } }));
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(arrayOfDocuments, new BsonArray { new BsonDocument("k", "a") }));
            hashtableSerializer.TryGetMemberSerializationInfo("a", out var memberInfo).Should().BeTrue();
            memberInfo.ElementName.Should().Be("a");
            arrayOfArrays.TryGetMemberSerializationInfo("a", out var noMemberInfo).Should().BeFalse();
            noMemberInfo.Should().BeNull();
            hashtableSerializer.KeySerializer.Should().NotBeNull();
            hashtableSerializer.Equals(null).Should().BeFalse();
            // the untyped key/value serializers are non-null but not guarded (unchanged)
            var unguarded = new DictionaryInterfaceImplementerSerializer<Hashtable>(DictionaryRepresentation.Document, null, null);
            unguarded.KeySerializer.Should().BeNull();
            unguarded.ValueSerializer.Should().BeNull();
            hashtableSerializer.WithKeySerializer(null).KeySerializer.Should().BeNull();

            // behavior (generic): null <-> BSON null; null values round-trip in every representation; guards
            foreach (var representation in new[] { DictionaryRepresentation.Document, DictionaryRepresentation.ArrayOfArrays, DictionaryRepresentation.ArrayOfDocuments })
            {
                var serializer = new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>, string, string>(representation);
                AssertNullRoundTrip(serializer);
                var dictionary = new Dictionary<string, string> { { "a", null } };
                DeserializeFromValue(serializer, SerializeToValue(serializer, dictionary)).Should().Equal(dictionary);
            }
            var genericArrayOfDocuments = new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>, string, string>(DictionaryRepresentation.ArrayOfDocuments);
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(genericArrayOfDocuments, new BsonArray { new BsonDocument("k", "a") }));
            Assert.Throws<ArgumentNullException>(() => DeserializeFromValue(genericArrayOfDocuments, new BsonArray { new BsonDocument { { "k", BsonNull.Value }, { "v", "x" } } }));
            var documentSerializer = new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>, string, string>();
            documentSerializer.TryGetItemSerializationInfo(out var noItemInfo).Should().BeFalse(); // string keys in the Document representation
            noItemInfo.Should().BeNull();
            genericArrayOfDocuments.TryGetItemSerializationInfo(out var itemInfo).Should().BeTrue();
            itemInfo.Serializer.Should().BeOfType<KeyValuePairSerializer<string, string>>();
            documentSerializer.TryGetMemberSerializationInfo("a", out var genericMemberInfo).Should().BeTrue();
            genericMemberInfo.Serializer.Should().BeSameAs(documentSerializer.ValueSerializer);
            genericArrayOfDocuments.TryGetMemberSerializationInfo("a", out var noGenericMemberInfo).Should().BeFalse();
            noGenericMemberInfo.Should().BeNull();
            ((IBsonDictionarySerializer)documentSerializer).KeySerializer.Should().BeSameAs(documentSerializer.KeySerializer);
            Assert.Throws<ArgumentNullException>(() => new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>, string, string>(DictionaryRepresentation.Document, null, StringSerializer.Instance)).ParamName.Should().Be("keySerializer");
            Assert.Throws<ArgumentNullException>(() => new DictionaryInterfaceImplementerSerializer<Dictionary<string, string>, string, string>(DictionaryRepresentation.Document, StringSerializer.Instance, null)).ParamName.Should().Be("valueSerializer");
            Assert.Throws<ArgumentNullException>(() => documentSerializer.WithKeySerializer(null)).ParamName.Should().Be("keySerializer");
            Assert.Throws<ArgumentNullException>(() => documentSerializer.WithValueSerializer(null)).ParamName.Should().Be("valueSerializer");
            documentSerializer.Equals(null).Should().BeFalse();

            // read-only and immutable dictionaries: null <-> BSON null and null values
            var readOnlySerializer = new ReadOnlyDictionaryInterfaceImplementerSerializer<ReadOnlyDictionary<string, string>, string, string>();
            AssertNullRoundTrip(readOnlySerializer);
            DeserializeFromValue(readOnlySerializer, new BsonDocument("a", BsonNull.Value))["a"].Should().BeNull();
            Assert.Throws<MissingMethodException>(() => DeserializeFromValue(new ReadOnlyDictionaryInterfaceImplementerSerializer<IReadOnlyDictionary<string, string>, string, string>(), new BsonDocument()));
            DeserializeFromValue(new ImmutableDictionarySerializer<string, string>(), new BsonDocument("a", BsonNull.Value))["a"].Should().BeNull();
            DeserializeFromValue(new ImmutableSortedDictionarySerializer<string, string>(), new BsonDocument("a", BsonNull.Value))["a"].Should().BeNull();
        }

        [Fact]
        public void Byte_bit_and_multidimensional_array_serializers_should_round_trip_null()
        {
            Property(typeof(ByteArraySerializer), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var type in new[] { typeof(ByteArraySerializer), typeof(BitArraySerializer) })
            {
                Return(Method(type, "WithRepresentation", typeof(BsonType))).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, type.Name);
            }
            foreach (var openType in new[] { typeof(TwoDimensionalArraySerializer<>), typeof(ThreeDimensionalArraySerializer<>) })
            {
                Param(OpenMember(openType, ".ctor", "itemSerializer"), 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
                Param(OpenMember(openType, ".ctor", "serializerRegistry"), 0).WriteState.Should().Be(NullabilityState.NotNull, openType.Name);
                Return((MethodInfo)OpenMember(openType, "WithItemSerializer", "itemSerializer")).ReadState.Should().Be(NullabilityState.NotNull, openType.Name);
                Param(OpenMember(openType, "Equals", "obj"), 0).WriteState.Should().Be(NullabilityState.Nullable, openType.Name);
            }
            Property(typeof(TwoDimensionalArraySerializer<int>), "ItemSerializer").ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: null <-> BSON null in every representation
            ByteArraySerializer.Instance.Should().NotBeNull();
            AssertNullRoundTrip(ByteArraySerializer.Instance);
            AssertNullRoundTrip(new ByteArraySerializer(BsonType.String));
            DeserializeFromValue(new ByteArraySerializer(BsonType.String), new BsonString("102")).Should().Equal(1, 2);
            AssertNullRoundTrip(new BitArraySerializer());
            AssertNullRoundTrip(new BitArraySerializer(BsonType.String));
            ByteArraySerializer.Instance.Equals(null).Should().BeFalse();

            // the document form of a BitArray requires Bytes (and Length)
            var bitArraySerializer = new BitArraySerializer();
            var bits = new BitArray(new[] { true, false, true });
            var bitsBson = SerializeToValue(bitArraySerializer, bits);
            bitsBson.Should().BeOfType<BsonDocument>();
            DeserializeFromValue(bitArraySerializer, bitsBson).Cast<bool>().Should().Equal(true, false, true);
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(bitArraySerializer, new BsonDocument("Length", 3)));

            var twoDimensional = new TwoDimensionalArraySerializer<string>();
            AssertNullRoundTrip(twoDimensional);
            var grid = new string[,] { { "a", null } };
            var gridBson = SerializeToValue(twoDimensional, grid);
            gridBson.Should().Be(new BsonArray { new BsonArray { "a", BsonNull.Value } });
            var gridResult = DeserializeFromValue(twoDimensional, gridBson);
            gridResult.GetLength(1).Should().Be(2);
            gridResult[0, 1].Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => new TwoDimensionalArraySerializer<string>((IBsonSerializer<string>)null)).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => new TwoDimensionalArraySerializer<string>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            Assert.Throws<FormatException>(() => DeserializeFromValue(twoDimensional, new BsonArray { new BsonArray { "a" }, new BsonArray() }));
            var threeDimensional = new ThreeDimensionalArraySerializer<string>();
            AssertNullRoundTrip(threeDimensional);
            var cube = new string[,,] { { { "a", null } } };
            var cubeBson = SerializeToValue(threeDimensional, cube);
            cubeBson.Should().Be(new BsonArray { new BsonArray { new BsonArray { "a", BsonNull.Value } } });
            var cubeResult = DeserializeFromValue(threeDimensional, cubeBson);
            cubeResult.GetLength(2).Should().Be(2);
            cubeResult[0, 0, 1].Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => new ThreeDimensionalArraySerializer<string>((IBsonSerializer<string>)null)).ParamName.Should().Be("itemSerializer");
            twoDimensional.Equals(null).Should().BeFalse();
        }

        private static void AssertMemoryRoundTrip<T>(params T[] items)
            where T : struct
        {
            var serializer = new MemorySerializer<T>(BsonType.Array);
            var bson = SerializeToValue(serializer, new Memory<T>(items));
            bson.Should().BeOfType<BsonArray>(typeof(T).Name);
            DeserializeFromValue(serializer, bson).ToArray().Should().Equal(items);
            DeserializeFromValue(new ReadonlyMemorySerializer<T>(BsonType.Array), bson).ToArray().Should().Equal(items);
        }

        [Fact]
        public void Memory_serializers_should_reject_null()
        {
            var openType = typeof(MemorySerializerBase<,>);
            Param(OpenMember(openType, "Equals", "obj"), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var createMemory = (MethodInfo)OpenMember(openType, "CreateMemory", "items");
            Param(createMemory, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return((MethodInfo)OpenMember(openType, "WithRepresentation", "representation")).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: a struct serializer: BSON null is rejected; every primitive item type round-trips (one reader per type)
            Assert.Throws<FormatException>(() => DeserializeFromValue(new MemorySerializer<int>(), BsonNull.Value));
            Assert.Throws<FormatException>(() => DeserializeFromValue(new ReadonlyMemorySerializer<byte>(), BsonNull.Value));
            AssertMemoryRoundTrip(true, false);
            AssertMemoryRoundTrip((sbyte)1, (sbyte)-1);
            AssertMemoryRoundTrip((byte)1, (byte)2);
            AssertMemoryRoundTrip('a', 'b');
            AssertMemoryRoundTrip((short)1, (short)-1);
            AssertMemoryRoundTrip((ushort)1, (ushort)2);
            AssertMemoryRoundTrip(1, -1);
            AssertMemoryRoundTrip(1u, 2u);
            AssertMemoryRoundTrip(1L, -1L);
            AssertMemoryRoundTrip(1UL, 2UL);
            AssertMemoryRoundTrip(1.5f, -1.5f);
            AssertMemoryRoundTrip(1.5, -1.5);
            AssertMemoryRoundTrip(1.5m, -1.5m);
            // bytes use the Binary representation by default (TItem is byte, so the byte[] is a TItem[])
            var bytesSerializer = new MemorySerializer<byte>();
            var bytesBson = SerializeToValue(bytesSerializer, new Memory<byte>(new byte[] { 1, 2 }));
            bytesBson.Should().BeOfType<BsonBinaryData>();
            DeserializeFromValue(bytesSerializer, bytesBson).ToArray().Should().Equal(1, 2);
            DeserializeFromValue(new ReadonlyMemorySerializer<byte>(), bytesBson).ToArray().Should().Equal(1, 2);
            Assert.Throws<FormatException>(() => DeserializeFromValue(new MemorySerializer<int>(), bytesBson));
            Assert.Throws<ArgumentOutOfRangeException>(() => new MemorySerializer<int>(BsonType.Binary));
            new MemorySerializer<int>().WithRepresentation(BsonType.Array).Should().NotBeNull();
            new MemorySerializer<int>().Equals(null).Should().BeFalse();
        }

        [Fact]
        public void BinaryVector_serializers_should_be_non_null_and_reject_null()
        {
            var vectorType = typeof(BinaryVectorSerializer<BinaryVectorFloat32, float>);
            ConcreteDeserializeReturnState(vectorType).Should().Be(NullabilityState.NotNull);
            ConcreteSerializeValueState(vectorType).Should().Be(NullabilityState.NotNull);
            ConcreteDeserializeReturnState(typeof(ArrayAsBinaryVectorSerializer<float>)).Should().Be(NullabilityState.NotNull);
            Param(Method(vectorType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var readAndValidate = NonPublicMethod(vectorType, "ReadAndValidateBsonBinaryData");
            Param(readAndValidate, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(readAndValidate).ReadState.Should().Be(NullabilityState.NotNull);
            var createSerializer = typeof(BinaryVectorSerializer).GetMethod("CreateSerializer", BindingFlags.Public | BindingFlags.Static);
            Param(createSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(createSerializer).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: vectors round-trip; BSON null is rejected; C# null is rejected for BinaryVector but written as an empty vector for an array (unchanged)
            var serializer = new BinaryVectorSerializer<BinaryVectorFloat32, float>(BinaryVectorDataType.Float32);
            var bson = SerializeToValue(serializer, new BinaryVectorFloat32(new[] { 1f, 2f }));
            DeserializeFromValue(serializer, bson).Data.ToArray().Should().Equal(1f, 2f);
            Assert.Throws<FormatException>(() => DeserializeFromValue(serializer, BsonNull.Value));
            Assert.Throws<NullReferenceException>(() => SerializeToValue(serializer, null));
            serializer.Equals(null).Should().BeFalse();
            var arraySerializer = new ArrayAsBinaryVectorSerializer<float>(BinaryVectorDataType.Float32);
            DeserializeFromValue(arraySerializer, bson).Should().Equal(1f, 2f);
            Assert.Throws<FormatException>(() => DeserializeFromValue(arraySerializer, BsonNull.Value));
            DeserializeFromValue(arraySerializer, SerializeToValue(arraySerializer, null)).Should().BeEmpty();

            // the internal factory: the array element type and the BinaryVector base type are always present
            BinaryVectorSerializer.CreateSerializer(typeof(float[]), BinaryVectorDataType.Float32).Should().BeOfType<ArrayAsBinaryVectorSerializer<float>>();
            BinaryVectorSerializer.CreateSerializer(typeof(BinaryVectorFloat32), BinaryVectorDataType.Float32).Should().BeOfType<BinaryVectorSerializer<BinaryVectorFloat32, float>>();
            BinaryVectorSerializer.CreateSerializer(typeof(Memory<float>), BinaryVectorDataType.Float32).Should().BeOfType<MemoryAsBinaryVectorSerializer<float>>();
            BinaryVectorSerializer.CreateSerializer(typeof(ReadOnlyMemory<float>), BinaryVectorDataType.Float32).Should().BeOfType<ReadOnlyMemoryAsBinaryVectorSerializer<float>>();
            Assert.Throws<NotSupportedException>(() => BinaryVectorSerializer.CreateSerializer(typeof(string), BinaryVectorDataType.Float32));
        }

        [Fact]
        public void IOrderedEnumerableSerializer_should_be_non_null_and_reject_null()
        {
            var openType = typeof(IOrderedEnumerableSerializer<>);
            var constructor = OpenMember(openType, ".ctor", "itemSerializer", "thenByExceptionMessage");
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var type = typeof(IOrderedEnumerableSerializer<string>);
            ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.NotNull);
            ConcreteSerializeValueState(type).Should().Be(NullabilityState.NotNull);
            AssertTryGetItemShape(Method(type, "TryGetItemSerializationInfo", typeof(BsonSerializationInfo).MakeByRefType()));
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var create = Method(typeof(IOrderedEnumerableSerializer), "Create", typeof(IBsonSerializer), typeof(string));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(create, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            // IOrderedEnumerable<T>.CreateOrderedEnumerable takes a nullable comparer (BCL)
            Param(typeof(OrderedEnumerableListWrapper<string>).GetMethod("CreateOrderedEnumerable").MakeGenericMethod(typeof(int)), 1).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: items (and null items) round-trip; BSON null and C# null are rejected (unchanged); ThenBy throws the message
            var serializer = new IOrderedEnumerableSerializer<string>(StringSerializer.Instance, "no ThenBy");
            var ordered = DeserializeFromValue(serializer, new BsonArray { "a", BsonNull.Value });
            ordered.Should().Equal("a", null);
            SerializeToValue(serializer, ordered).Should().Be(new BsonArray { "a", BsonNull.Value });
            Assert.Throws<InvalidOperationException>(() => ordered.ThenBy(x => x).ToList()).Message.Should().Be("no ThenBy");
            Assert.Throws<InvalidOperationException>(() => DeserializeFromValue(serializer, BsonNull.Value));
            Assert.Throws<NullReferenceException>(() => SerializeToValue(serializer, null));
            serializer.TryGetItemSerializationInfo(out var info).Should().BeTrue();
            info.Serializer.Should().BeSameAs(StringSerializer.Instance);
            Assert.Throws<ArgumentNullException>(() => new IOrderedEnumerableSerializer<string>(null, "x")).ParamName.Should().Be("itemSerializer");
            Assert.Throws<ArgumentNullException>(() => new IOrderedEnumerableSerializer<string>(StringSerializer.Instance, null)).ParamName.Should().Be("thenByExceptionMessage");
            IOrderedEnumerableSerializer.Create(StringSerializer.Instance, "x").Should().BeOfType<IOrderedEnumerableSerializer<string>>();
            Assert.Throws<ArgumentNullException>(() => IOrderedEnumerableSerializer.Create(null, "x")).ParamName.Should().Be("itemSerializer");
            serializer.Equals(null).Should().BeFalse();

            // ArraySerializer.Create does not guard its argument (unchanged)
            var createArray = Method(typeof(MongoDB.Bson.Serialization.Serializers.ArraySerializer), "Create", typeof(IBsonSerializer));
            Param(createArray, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(createArray).ReadState.Should().Be(NullabilityState.NotNull);
            MongoDB.Bson.Serialization.Serializers.ArraySerializer.Create(StringSerializer.Instance).Should().BeOfType<ArraySerializer<string>>();
            Assert.Throws<NullReferenceException>(() => MongoDB.Bson.Serialization.Serializers.ArraySerializer.Create(null));
        }

        [Fact]
        public void Raw_and_lazy_array_serializers_should_handle_slices()
        {
            ConcreteDeserializeReturnState(typeof(RawBsonArraySerializer)).Should().Be(NullabilityState.NotNull);
            ConcreteDeserializeReturnState(typeof(LazyBsonArraySerializer)).Should().Be(NullabilityState.NotNull);
            var bytes = new BsonDocument("a", new BsonArray { 1, 2 }).ToBson();

            // RawBsonArray.Slice is non-null until Dispose, so a live array writes its slice; a disposed array's null slice
            // reaches the writer (unchanged)
            var rawSerializer = new RawBsonArraySerializer();
            var raw = (RawBsonArray)new RawBsonDocument(bytes)["a"];
            raw.Slice.Should().NotBeNull();
            SerializeToValue(rawSerializer, raw).Should().Be(new BsonArray { 1, 2 });
            DeserializeFromValue(rawSerializer, new BsonArray { 1 }).Should().BeOfType<RawBsonArray>();
            raw.Dispose();
            raw.Slice.Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => SerializeToValue(rawSerializer, raw));
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(rawSerializer, null));

            // LazyBsonArray.Slice is IByteBuffer? (null once materialized); the serializer writes the slice while it is non-null.
            // The null-slice branch is not exercised here: it forwards to BsonArraySerializer, which dispatches back to this
            // serializer for the LazyBsonArray actual type and recurses (pre-existing, unchanged; as LazyBsonDocumentSerializer)
            var lazySerializer = new LazyBsonArraySerializer();
            var lazy = (LazyBsonArray)new LazyBsonDocument(bytes)["a"];
            lazy.Slice.Should().NotBeNull();
            SerializeToValue(lazySerializer, lazy).Should().Be(new BsonArray { 1, 2 });
            lazy.Count.Should().Be(2);
            lazy.Slice.Should().BeNull();
            DeserializeFromValue(lazySerializer, new BsonArray { 1 }).Should().BeOfType<LazyBsonArray>();
            Assert.Throws<BsonSerializationException>(() => SerializeToValue(lazySerializer, null));
        }

        // every nullability flag the compiler recorded for a type's base type (and its type arguments); empty when oblivious
        private static byte[] BaseTypeNullableFlags(Type type)
        {
            var attribute = type.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            if (attribute == null)
            {
                return Array.Empty<byte>();
            }

            var argument = attribute.ConstructorArguments[0];
            return argument.Value is byte b
                ? new[] { b }
                : ((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).Select(a => (byte)a.Value).ToArray();
        }

        [Fact]
        public void TupleSerializers_should_declare_nullable_value_type_with_non_null_item_serializers()
        {
            // decision 1: SealedClassSerializerBase maps BSON null <-> C# null and the serializer fixes the Tuple<...> type (the caller
            // only chooses the item types), so each declares SealedClassSerializerBase<Tuple<...>?>; items carry their own nullability
            foreach (var type in new[] { typeof(TupleSerializer<string>), typeof(TupleSerializer<int, string>), typeof(TupleSerializer<int, string, int, string, int, string, int, Tuple<string>>) })
            {
                // the base type argument is written 'Tuple<...>?' (on an oblivious subclass the context falls back to the base's
                // 'class?' constraint and also reports Nullable, so the recorded flags are checked as well)
                BaseTypeNullableFlags(type.GetGenericTypeDefinition()).Should().Contain(2, type.Name);
                ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.Nullable, type.Name);
                ConcreteSerializeValueState(type).Should().Be(NullabilityState.Nullable, type.Name);
                var deserializeValue = type.GetMethod("DeserializeValue", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                Return(deserializeValue).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                var serializeValue = type.GetMethod("SerializeValue", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                Param(serializeValue, 2).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Property(type, "Item1Serializer").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Return(Method(type, "GetItemSerializer", typeof(int))).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, type.Name);
                Param(Constructor(type, typeof(IBsonSerializerRegistry)), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }
            Param(Constructor(typeof(TupleSerializer<string>), typeof(IBsonSerializer<string>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(TupleSerializer<int, string, int, string, int, string, int, Tuple<string>>), "RestSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            // Tuple<T1, ..., T7, TRest> requires 'TRest : notnull' (BCL), so the serializer repeats it
            GenericParameterFlag(typeof(TupleSerializer<,,,,,,,>), 7).Should().Be(1);
            Return(Method(typeof(IBsonTupleSerializer), "GetItemSerializer", typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);
            var create = Method(typeof(TupleSerializer), "Create", typeof(IEnumerable<IBsonSerializer>));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(TupleSerializer), "TryParseItemName", typeof(string), typeof(int).MakeByRefType()), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: C# null <-> BSON null; null items round-trip; the item serializers are non-null (guarded or looked up)
            var serializer = new TupleSerializer<string>();
            AssertNullRoundTrip(serializer);
            SerializeToValue(serializer, Tuple.Create<string>(null)).Should().Be(new BsonArray { BsonNull.Value });
            DeserializeFromValue(serializer, new BsonArray { BsonNull.Value }).Item1.Should().BeNull();
            serializer.Item1Serializer.Should().BeOfType<StringSerializer>();
            serializer.GetItemSerializer(1).Should().BeSameAs(serializer.Item1Serializer);
            Assert.Throws<IndexOutOfRangeException>(() => serializer.GetItemSerializer(2));
            Assert.Throws<ArgumentNullException>(() => new TupleSerializer<string>((IBsonSerializer<string>)null)).ParamName.Should().Be("item1Serializer");
            Assert.Throws<ArgumentNullException>(() => new TupleSerializer<string>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            Assert.Throws<ArgumentNullException>(() => new TupleSerializer<int, string>(Int32Serializer.Instance, null)).ParamName.Should().Be("item2Serializer");
            serializer.Equals(null).Should().BeFalse();
            serializer.Equals(new TupleSerializer<string>()).Should().BeTrue();

            var pairSerializer = new TupleSerializer<int, string>();
            AssertNullRoundTrip(pairSerializer);
            DeserializeFromValue(pairSerializer, SerializeToValue(pairSerializer, Tuple.Create(1, (string)null))).Should().Be(Tuple.Create(1, (string)null));
            Assert.Throws<InvalidOperationException>(() => DeserializeFromValue(pairSerializer, new BsonInt32(1))); // the reader rejects it (unchanged)

            // the largest arity: Rest is a nested Tuple serialized by RestSerializer
            var octupleSerializer = new TupleSerializer<int, string, int, string, int, string, int, Tuple<string>>();
            AssertNullRoundTrip(octupleSerializer);
            var octuple = new Tuple<int, string, int, string, int, string, int, Tuple<string>>(1, null, 3, "d", 5, null, 7, Tuple.Create<string>(null));
            var octupleBson = SerializeToValue(octupleSerializer, octuple);
            octupleBson.Should().Be(new BsonArray { 1, BsonNull.Value, 3, "d", 5, BsonNull.Value, 7, new BsonArray { BsonNull.Value } });
            DeserializeFromValue(octupleSerializer, octupleBson).Should().Be(octuple);
            octupleSerializer.GetItemSerializer(8).Should().BeSameAs(octupleSerializer.RestSerializer);

            // the factory and item-name parser: neither guards its argument explicitly; the BCL rejects null
            TupleSerializer.Create(new IBsonSerializer[] { StringSerializer.Instance }).Should().BeOfType<TupleSerializer<string>>();
            Assert.Throws<ArgumentNullException>(() => TupleSerializer.Create(null));
            TupleSerializer.TryParseItemName("Rest", out var restNumber).Should().BeTrue();
            restNumber.Should().Be(8);
            TupleSerializer.TryParseItemName("Item3", out var itemNumber).Should().BeTrue();
            itemNumber.Should().Be(3);
            TupleSerializer.TryParseItemName("Other", out _).Should().BeFalse();
            Assert.Throws<ArgumentNullException>(() => TupleSerializer.TryParseItemName(null, out _));
        }

        [Fact]
        public void ValueTupleSerializers_should_be_non_null_with_items_carrying_their_own_nullability()
        {
            // ValueTuple<...> is a struct (StructSerializerBase): no '?' on the value; item serializers are non-null
            foreach (var type in new[] { typeof(ValueTupleSerializer<string>), typeof(ValueTupleSerializer<int, string>), typeof(ValueTupleSerializer<int, string, int, string, int, string, int, ValueTuple<string>>) })
            {
                ConcreteDeserializeReturnState(type).Should().Be(NullabilityState.NotNull, type.Name);
                Property(type, "Item1Serializer").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Return(Method(type, "GetItemSerializer", typeof(int))).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, type.Name);
                Param(Constructor(type, typeof(IBsonSerializerRegistry)), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }
            Param(Constructor(typeof(ValueTupleSerializer<string>), typeof(IBsonSerializer<string>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ValueTupleSerializer<int, string, int, string, int, string, int, ValueTuple<string>>), "RestSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            var create = Method(typeof(ValueTupleSerializer), "Create", typeof(IEnumerable<IBsonSerializer>));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: null items round-trip in both the array and the document forms
            var serializer = new ValueTupleSerializer<string>();
            SerializeToValue(serializer, new ValueTuple<string>(null)).Should().Be(new BsonArray { BsonNull.Value });
            DeserializeFromValue(serializer, new BsonArray { BsonNull.Value }).Item1.Should().BeNull();
            DeserializeFromValue(serializer, new BsonDocument("Item1", BsonNull.Value)).Item1.Should().BeNull();
            DeserializeFromValue(serializer, new BsonDocument("Item1", "a")).Item1.Should().Be("a");
            // an item missing from the document form stays default(T) (null for a reference type), unchanged
            DeserializeFromValue(serializer, new BsonDocument()).Item1.Should().BeNull();
            DeserializeFromValue(new ValueTupleSerializer<int, string>(), new BsonDocument()).Should().Be((0, (string)null));
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(serializer, new BsonDocument("Item2", 1)));
            // BSON null and C# null are not ValueTuples (unchanged)
            Assert.Throws<BsonSerializationException>(() => DeserializeFromValue(serializer, BsonNull.Value));
            Assert.Throws<NullReferenceException>(() => SerializeToValueUntyped(serializer, null));

            serializer.Item1Serializer.Should().BeOfType<StringSerializer>();
            serializer.GetItemSerializer(1).Should().BeSameAs(serializer.Item1Serializer);
            Assert.Throws<IndexOutOfRangeException>(() => serializer.GetItemSerializer(2));
            Assert.Throws<ArgumentNullException>(() => new ValueTupleSerializer<string>((IBsonSerializer<string>)null)).ParamName.Should().Be("item1Serializer");
            Assert.Throws<ArgumentNullException>(() => new ValueTupleSerializer<string>((IBsonSerializerRegistry)null)).ParamName.Should().Be("serializerRegistry");
            Assert.Throws<ArgumentNullException>(() => new ValueTupleSerializer<int, string>(Int32Serializer.Instance, null)).ParamName.Should().Be("item2Serializer");
            serializer.Equals(null).Should().BeFalse();
            serializer.Equals(new ValueTupleSerializer<string>()).Should().BeTrue();

            // the largest arity: Rest is a nested ValueTuple; a missing Rest is default(TRest), whose items are default too
            var octupleSerializer = new ValueTupleSerializer<int, string, int, string, int, string, int, ValueTuple<string>>();
            var octuple = new ValueTuple<int, string, int, string, int, string, int, ValueTuple<string>>(1, null, 3, "d", 5, null, 7, new ValueTuple<string>(null));
            var octupleBson = SerializeToValue(octupleSerializer, octuple);
            octupleBson.Should().Be(new BsonArray { 1, BsonNull.Value, 3, "d", 5, BsonNull.Value, 7, new BsonArray { BsonNull.Value } });
            DeserializeFromValue(octupleSerializer, octupleBson).Should().Be(octuple);
            DeserializeFromValue(octupleSerializer, new BsonDocument("Item1", 1)).Should().Be(new ValueTuple<int, string, int, string, int, string, int, ValueTuple<string>>(1, null, 0, null, 0, null, 0, default));
            octupleSerializer.GetItemSerializer(8).Should().BeSameAs(octupleSerializer.RestSerializer);

            // the factory: no explicit guard; the BCL rejects null
            ValueTupleSerializer.Create(new IBsonSerializer[] { StringSerializer.Instance }).Should().BeOfType<ValueTupleSerializer<string>>();
            Assert.Throws<ArgumentNullException>(() => ValueTupleSerializer.Create(null));
        }
    }
}
#endif
