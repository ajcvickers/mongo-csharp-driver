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
using Xunit;

namespace MongoDB.Bson.Tests.Serialization
{
    // Contract tests for the nullable rollout of Serialization/: annotations that encode a deliberate decision must be visible to consumers through reflection.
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
    }
}
#endif
