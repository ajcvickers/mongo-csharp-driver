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
    }
}
#endif
