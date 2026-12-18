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
using System.Net.Security;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Authentication.Oidc;
using MongoDB.Driver.Core.Connections;
using Xunit;

namespace MongoDB.Driver.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver root settings, credential, URL, identity and
    // session types (Pass 1i): annotations that encode a deliberate decision must be visible to consumers through
    // reflection. These tests never connect to a server and do not change global state.
    public class NullableRootSettingsContractTests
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

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(field);
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static, parameterTypes);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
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

        private static void AssertEqualityMembersAcceptNull(Type type)
        {
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(object.Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { "op_Equality", "op_Inequality" })
            {
                var op = Method(type, name, type, type);
                Param(op, 0).WriteState.Should().Be(NullabilityState.Nullable);
                Param(op, 1).WriteState.Should().Be(NullabilityState.Nullable);
            }
        }

        private static void AssertThrowsArgumentNull(string paramName, Action action)
        {
            var exception = Record.Exception(action);
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be(paramName);
        }

        // Reads one flag of the compiler-emitted NullableAttribute on a type (position 0 is the base type itself,
        // position 1 its first type argument), falling back to NullableContextAttribute (0 = oblivious).
        private static byte BaseTypeFlag(Type type, int position)
        {
            var attribute = type.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute");
            if (attribute != null)
            {
                var argument = attribute.ConstructorArguments[0];
                return argument.Value is byte b
                    ? b
                    : (byte)((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value).ElementAt(position).Value;
            }

            for (var current = type; current != null; current = current.DeclaringType)
            {
                var context = current.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableContextAttribute");
                if (context != null)
                {
                    return (byte)context.ConstructorArguments[0].Value;
                }
            }

            return 0;
        }

        // Values are wrapped in a { v : ... } document so that BSON null can be written and read.
        private static byte[] ToWrappedBson(IBsonSerializer serializer, object value)
        {
            using var stream = new MemoryStream();
            using (var writer = new BsonBinaryWriter(stream))
            {
                writer.WriteStartDocument();
                writer.WriteName("v");
                serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
                writer.WriteEndDocument();
            }

            return stream.ToArray();
        }

        private static object FromWrappedBson(IBsonSerializer serializer, byte[] bytes)
        {
            using var reader = new BsonBinaryReader(new MemoryStream(bytes));
            reader.ReadStartDocument();
            reader.ReadName("v");
            var value = serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
            reader.ReadEndDocument();
            return value;
        }

        // ---- ServerVersion (an enum plus an internal extension class: directive only) ----

        [Fact]
        public void ServerVersion_should_be_an_unchanged_enum()
        {
            typeof(ServerVersion).IsEnum.Should().BeTrue("ServerVersion has no constructor, Parse, TryParse, Equals or CompareTo to annotate");
            Enum.GetNames(typeof(ServerVersion)).First().Should().Be("Server26");
            Enum.GetNames(typeof(ServerVersion)).Last().Should().Be("Server91");
        }

        // ---- Setting<T> ----

        [Fact]
        public void Setting_Value_should_be_maybe_null_because_an_unset_setting_returns_default()
        {
            // T carries its own nullability; [MaybeNull] says the getter returns default(T) while the setting is unset.
            // (Bare type-parameter write state is not asserted: reflection reports it as Unknown on some TFMs.)
            var type = typeof(Setting<string>);
            Property(type, nameof(Setting<string>.Value)).ReadState.Should().Be(NullabilityState.Nullable);
            // the compiler emits a property-level [MaybeNull] on the getter's return value
            type.GetProperty(nameof(Setting<string>.Value)).GetMethod.ReturnParameter.GetCustomAttribute<MaybeNullAttribute>().Should().NotBeNull();
            Return(Method(type, nameof(object.ToString))).ReadState.Should().Be(NullabilityState.NotNull);

            var setting = default(Setting<string>);
            setting.HasBeenSet.Should().BeFalse();
            setting.Value.Should().BeNull();
            setting.ToString().Should().Be("default");

            setting.Value = null;
            setting.HasBeenSet.Should().BeTrue();
            setting.ToString().Should().Be("null");

            setting.Value = "x";
            setting.Value.Should().Be("x");
            setting.ToString().Should().Be("x");

            setting.Reset();
            setting.HasBeenSet.Should().BeFalse();
            setting.Value.Should().BeNull();

            var valueSetting = default(Setting<int>);
            valueSetting.Value.Should().Be(0);
            valueSetting.Value = 3;
            valueSetting.ToString().Should().Be("3");
        }

        // ---- MongoServerAddress ----

        [Fact]
        public void MongoServerAddress_constructors_and_Host_should_be_non_null()
        {
            var type = typeof(MongoServerAddress);
            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, typeof(string), typeof(int)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoServerAddress.Host)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(object.ToString))).ReadState.Should().Be(NullabilityState.NotNull);

            AssertThrowsArgumentNull("host", () => new MongoServerAddress(null));
            AssertThrowsArgumentNull("host", () => new MongoServerAddress(null, 1));
            Record.Exception(() => new MongoServerAddress("a:b")).Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("host");
            var address = new MongoServerAddress("localhost");
            address.Host.Should().Be("localhost");
            address.Port.Should().Be(27017);
            address.ToString().Should().Be("MongoServerAddress");
        }

        [Fact]
        public void MongoServerAddress_Parse_and_TryParse_should_have_the_expected_shapes()
        {
            var type = typeof(MongoServerAddress);
            var parse = Method(type, nameof(MongoServerAddress.Parse), typeof(string));
            Param(parse, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(parse).ReadState.Should().Be(NullabilityState.NotNull);
            var tryParse = Method(type, nameof(MongoServerAddress.TryParse), typeof(string), type.MakeByRefType());
            Param(tryParse, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryParse.GetParameters()[0]).ReturnValue.Should().BeTrue();
            Param(tryParse, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryParse.GetParameters()[1]).ReturnValue.Should().BeTrue();

            // behavior: Parse(null) is a FormatException (no guard; null is just an invalid string)
            Assert.Throws<FormatException>(() => MongoServerAddress.Parse(null));
            Assert.Throws<FormatException>(() => MongoServerAddress.Parse("a:b:c"));
            var parsed = MongoServerAddress.Parse("example.com:1234");
            parsed.Host.Should().Be("example.com");
            parsed.Port.Should().Be(1234);
            MongoServerAddress.TryParse(null, out var result).Should().BeFalse();
            result.Should().BeNull();
            MongoServerAddress.TryParse("a,b", out result).Should().BeFalse();
            result.Should().BeNull();
            MongoServerAddress.TryParse("[::1]", out result).Should().BeTrue();
            result.Host.Should().Be("[::1]");
            result.Port.Should().Be(27017);
        }

        [Fact]
        public void MongoServerAddress_equality_members_should_accept_null()
        {
            AssertEqualityMembersAcceptNull(typeof(MongoServerAddress));

            var address = new MongoServerAddress("Example.com", 1);
            MongoServerAddress nullAddress = null;
            address.Equals((object)null).Should().BeFalse();
            address.Equals((MongoServerAddress)null).Should().BeFalse();
            (address == null).Should().BeFalse();
            (null == address).Should().BeFalse();
            (address != null).Should().BeTrue();
            (nullAddress == null).Should().BeTrue();
            address.Equals(new MongoServerAddress("example.COM", 1)).Should().BeTrue("host comparison ignores case");
            address.GetHashCode().Should().Be(new MongoServerAddress("example.com", 1).GetHashCode());
            address.Equals(new MongoServerAddress("example.com", 2)).Should().BeFalse();
        }

        // ---- MongoDBRef ----

        [Fact]
        public void MongoDBRef_DatabaseName_should_be_nullable_and_the_other_members_non_null()
        {
            var type = typeof(MongoDBRef);
            Property(type, nameof(MongoDBRef.DatabaseName)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(MongoDBRef.CollectionName)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoDBRef.Id)).ReadState.Should().Be(NullabilityState.NotNull);
            var ctor2 = Constructor(type, typeof(string), typeof(BsonValue));
            Param(ctor2, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor2, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var ctor3 = Constructor(type, typeof(string), typeof(string), typeof(BsonValue));
            Param(ctor3, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor3, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor3, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(object.ToString))).ReadState.Should().Be(NullabilityState.NotNull);

            var dbRef = new MongoDBRef("c", 1);
            dbRef.DatabaseName.Should().BeNull();
            dbRef.CollectionName.Should().Be("c");
            dbRef.Id.Should().Be(new BsonInt32(1));
            dbRef.ToString().Should().Be("new MongoDBRef(\"c\", 1)");
            new MongoDBRef(null, "c", 1).Should().Be(dbRef);
            new MongoDBRef("d", "c", 1).ToString().Should().Be("new MongoDBRef(\"d\", \"c\", 1)");
            AssertThrowsArgumentNull("collectionName", () => new MongoDBRef(null, 1));
            AssertThrowsArgumentNull("id", () => new MongoDBRef("c", null));
            AssertThrowsArgumentNull("collectionName", () => new MongoDBRef("d", null, 1));
            AssertThrowsArgumentNull("id", () => new MongoDBRef("d", "c", null));
        }

        [Fact]
        public void MongoDBRef_equality_members_should_accept_null()
        {
            var type = typeof(MongoDBRef);
            AssertEqualityMembersAcceptNull(type);
            var staticEquals = Method(type, nameof(object.Equals), type, type);
            Param(staticEquals, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(staticEquals, 1).WriteState.Should().Be(NullabilityState.Nullable);

            var dbRef = new MongoDBRef("c", 1);
            MongoDBRef nullRef = null;
            dbRef.Equals((object)null).Should().BeFalse();
            dbRef.Equals((MongoDBRef)null).Should().BeFalse();
            MongoDBRef.Equals(nullRef, nullRef).Should().BeTrue();
            MongoDBRef.Equals(nullRef, dbRef).Should().BeFalse();
            MongoDBRef.Equals(dbRef, nullRef).Should().BeFalse();
            (dbRef == null).Should().BeFalse();
            (nullRef == null).Should().BeTrue();
            (dbRef != null).Should().BeTrue();
            dbRef.GetHashCode().Should().Be(new MongoDBRef("c", 1).GetHashCode(), "a null database name hashes as 0");
            dbRef.Equals(new MongoDBRef("d", "c", 1)).Should().BeFalse();
        }

        [Fact]
        public void MongoDBRefSerializer_should_declare_a_nullable_value_type_argument()
        {
            var type = typeof(MongoDBRefSerializer);
            type.BaseType.Should().Be(typeof(ClassSerializerBase<MongoDBRef>));
            // ClassSerializerBase<TValue> maps BSON null to C# null, so TValue is declared nullable (Bson 1c: StringSerializer : SealedClassSerializerBase<string?>)
            BaseTypeFlag(type, 1).Should().Be(2, "MongoDBRefSerializer should derive from ClassSerializerBase<MongoDBRef?>");
            Return(Method(type, "Deserialize", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs))).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Serialize", typeof(BsonSerializationContext), typeof(BsonSerializationArgs), typeof(MongoDBRef)), 2).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, "DeserializeValue", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "SerializeValue", typeof(BsonSerializationContext), typeof(BsonSerializationArgs), typeof(MongoDBRef)), 2).WriteState.Should().Be(NullabilityState.NotNull);

            var tryGet = Method(type, nameof(MongoDBRefSerializer.TryGetMemberSerializationInfo), typeof(string), typeof(BsonSerializationInfo).MakeByRefType());
            Param(tryGet, 0).WriteState.Should().Be(NullabilityState.NotNull, "IBsonDocumentSerializer declares a non-null member name");
            Param(tryGet, 1).ReadState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(tryGet.GetParameters()[1]).ReturnValue.Should().BeTrue();

            var serializer = new MongoDBRefSerializer();
            serializer.TryGetMemberSerializationInfo("DatabaseName", out var info).Should().BeTrue();
            info.ElementName.Should().Be("$db");
            serializer.TryGetMemberSerializationInfo("Other", out info).Should().BeFalse();
            info.Should().BeNull();
            serializer.TryGetMemberSerializationInfo(null, out info).Should().BeFalse("unchanged: a null name falls to the default case");
            info.Should().BeNull();
        }

        [Fact]
        public void MongoDBRefSerializer_should_round_trip_and_map_BSON_null_to_null()
        {
            var serializer = new MongoDBRefSerializer();

            var nullBytes = ToWrappedBson(serializer, null);
            nullBytes.Should().Equal(new BsonDocument("v", BsonNull.Value).ToBson());
            FromWrappedBson(serializer, nullBytes).Should().BeNull();

            var withoutDatabase = new MongoDBRef("c", 1);
            var bytes = ToWrappedBson(serializer, withoutDatabase);
            bytes.Should().Equal(BsonDocument.Parse("{ v : { $ref : 'c', $id : 1 } }").ToBson(), "a null database name is omitted");
            var rehydrated = (MongoDBRef)FromWrappedBson(serializer, bytes);
            rehydrated.DatabaseName.Should().BeNull();
            rehydrated.Should().Be(withoutDatabase);

            var withDatabase = new MongoDBRef("d", "c", "x");
            bytes = ToWrappedBson(serializer, withDatabase);
            bytes.Should().Equal(BsonDocument.Parse("{ v : { $ref : 'c', $id : 'x', $db : 'd' } }").ToBson());
            FromWrappedBson(serializer, bytes).Should().Be(withDatabase);

            // $id : null deserializes to BsonNull.Value (not C# null), so the constructor guard is not reached
            var nullId = (MongoDBRef)FromWrappedBson(serializer, BsonDocument.Parse("{ v : { $ref : 'c', $id : null } }").ToBson());
            nullId.Id.Should().Be(BsonNull.Value);

            // $ref and $id are required members
            Record.Exception(() => FromWrappedBson(serializer, BsonDocument.Parse("{ v : { $id : 1 } }").ToBson()))
                .Should().BeOfType<BsonSerializationException>().Which.Message.Should().Be("Missing element: '$ref'.");
            Record.Exception(() => FromWrappedBson(serializer, BsonDocument.Parse("{ v : { $ref : 'c' } }").ToBson()))
                .Should().BeOfType<BsonSerializationException>().Which.Message.Should().Be("Missing element: '$id'.");

            BsonSerializer.LookupSerializer<MongoDBRef>().Should().BeOfType<MongoDBRefSerializer>();
        }

        // ---- MongoDefaults ----

        [Fact]
        public void MongoDefaults_AuthenticationMechanism_should_be_nullable_and_the_encodings_non_null()
        {
            var type = typeof(MongoDefaults);
            var mechanism = Property(type, nameof(MongoDefaults.AuthenticationMechanism));
            mechanism.ReadState.Should().Be(NullabilityState.Nullable);
            mechanism.WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { nameof(MongoDefaults.ReadEncoding), nameof(MongoDefaults.WriteEncoding) })
            {
                var encoding = Property(type, name);
                encoding.ReadState.Should().Be(NullabilityState.NotNull);
                encoding.WriteState.Should().Be(NullabilityState.NotNull);
            }

            // behavior (read-only: the defaults are global state): the encoding setters reject null before assigning
            MongoDefaults.ReadEncoding.Should().NotBeNull();
            MongoDefaults.WriteEncoding.Should().NotBeNull();
            AssertThrowsArgumentNull("value", () => MongoDefaults.ReadEncoding = null);
            AssertThrowsArgumentNull("value", () => MongoDefaults.WriteEncoding = null);
            MongoDefaults.ReadEncoding.Should().NotBeNull();
            MongoDefaults.WriteEncoding.Should().NotBeNull();
        }

        // ---- MongoUtils ----

        [Fact]
        public void MongoUtils_members_should_be_non_null()
        {
            var type = typeof(MongoUtils);
            var hash = Method(type, nameof(MongoUtils.Hash), typeof(string));
            Param(hash, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(hash).ReadState.Should().Be(NullabilityState.NotNull);
            var toCamelCase = Method(type, nameof(MongoUtils.ToCamelCase), typeof(string));
            Param(toCamelCase, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(toCamelCase).ReadState.Should().Be(NullabilityState.NotNull);

            MongoUtils.Hash("abc").Should().Be("900150983cd24fb0d6963f7d28e17f72");
            Record.Exception(() => MongoUtils.Hash(null)).Should().BeOfType<ArgumentNullException>("Encoding.GetBytes rejects null");
            MongoUtils.ToCamelCase("AbcDef").Should().Be("abcDef");
            MongoUtils.ToCamelCase("").Should().Be("");
            Record.Exception(() => MongoUtils.ToCamelCase(null)).Should().BeOfType<NullReferenceException>("unchanged: no guard");
            MongoUtils.TimeSpanFromMicroseconds(5).Should().Be(TimeSpan.FromTicks(50));
        }

        // ---- MongoTelemetry ----

        [Fact]
        public void MongoTelemetry_internal_members_should_have_the_expected_shapes()
        {
            var type = typeof(MongoTelemetry);
            MongoTelemetry.ActivitySourceName.Should().Be("MongoDB.Driver");
            Field(type, nameof(MongoTelemetry.ActivitySource)).ReadState.Should().Be(NullabilityState.NotNull);

            var startCommand = Method(type, nameof(MongoTelemetry.StartCommandActivity),
                typeof(string), typeof(BsonDocument), typeof(DatabaseNamespace), typeof(ConnectionId), typeof(BsonDocument), typeof(long?), typeof(int));
            Return(startCommand).ReadState.Should().Be(NullabilityState.Nullable);
            Param(startCommand, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(startCommand, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(startCommand, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(startCommand, 3).WriteState.Should().Be(NullabilityState.Nullable);
            Param(startCommand, 4).WriteState.Should().Be(NullabilityState.Nullable);

            var complete = Method(type, nameof(MongoTelemetry.CompleteCommandActivity), typeof(Activity), typeof(BsonDocument));
            Param(complete, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(complete, 1).WriteState.Should().Be(NullabilityState.Nullable);

            var startOperation = Method(type, nameof(MongoTelemetry.StartOperationActivity), typeof(string), typeof(string), typeof(string));
            Return(startOperation).ReadState.Should().Be(NullabilityState.Nullable);
            Param(startOperation, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(startOperation, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(startOperation, 2).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(MongoTelemetry.StartOperationActivity), typeof(OperationContext))).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(MongoTelemetry.StartTransactionActivity))).ReadState.Should().Be(NullabilityState.Nullable);

            var recordException = Method(type, nameof(MongoTelemetry.RecordException), typeof(Activity), typeof(Exception), typeof(bool));
            Param(recordException, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(recordException, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: null activities and missing operation names are tolerated
            MongoTelemetry.StartOperationActivity(null, null).Should().BeNull();
            MongoTelemetry.StartOperationActivity("", "db").Should().BeNull();
            MongoTelemetry.CompleteCommandActivity(null, null);
            MongoTelemetry.RecordException(null, new Exception("x"));
        }

        // ---- SslSettings ----

        [Fact]
        public void SslSettings_optional_members_should_be_nullable()
        {
            var type = typeof(SslSettings);
            foreach (var name in new[] { nameof(SslSettings.ClientCertificates), nameof(SslSettings.ClientCertificateSelectionCallback), nameof(SslSettings.ServerCertificateValidationCallback) })
            {
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.Nullable, name);
                property.WriteState.Should().Be(NullabilityState.Nullable, name);
            }
            Property(type, nameof(SslSettings.ClientCertificates)).GenericTypeArguments.Single().ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(SslSettings.ClientCertificateCollection)).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(SslSettings.Clone))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(SslSettings.Freeze))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(object.ToString))).ReadState.Should().Be(NullabilityState.NotNull);

            var settings = new SslSettings();
            settings.ClientCertificates.Should().BeNull();
            settings.ClientCertificateCollection.Should().BeNull();
            settings.ClientCertificateSelectionCallback.Should().BeNull();
            settings.ServerCertificateValidationCallback.Should().BeNull();
            settings.CheckCertificateRevocation.Should().BeFalse();
            settings.EnabledSslProtocols.Should().Be(SslProtocols.Tls12 | (SslProtocols)12288); // Tls13 | Tls12
            settings.ToString().Should().Be("{CheckCertificateRevocation=False,EnabledProtocols=Tls12, Tls13}");

            settings.ClientCertificates = new X509Certificate[0];
            settings.ClientCertificates.Should().BeEmpty();
            settings.ClientCertificateCollection.Should().NotBeNull();
            settings.ClientCertificates = null;
            settings.ClientCertificates.Should().BeNull();
            settings.ClientCertificateCollection.Should().BeNull();

            RemoteCertificateValidationCallback validate = (sender, certificate, chain, errors) => true;
            settings.ServerCertificateValidationCallback = validate;
            settings.ServerCertificateValidationCallback = null;
            settings.ServerCertificateValidationCallback.Should().BeNull();
        }

        [Fact]
        public void SslSettings_equality_clone_and_freeze_should_handle_unset_members()
        {
            AssertEqualityMembersAcceptNull(typeof(SslSettings));

            var settings = new SslSettings();
            SslSettings nullSettings = null;
            settings.Equals((object)null).Should().BeFalse();
            settings.Equals((SslSettings)null).Should().BeFalse();
            (settings == null).Should().BeFalse();
            (nullSettings == null).Should().BeTrue();
            (settings != null).Should().BeTrue();

            var other = new SslSettings();
            settings.Equals(other).Should().BeTrue("unset members compare equal");
            settings.GetHashCode().Should().Be(other.GetHashCode());
            other.ClientCertificates = new X509Certificate[0];
            settings.Equals(other).Should().BeFalse("a null certificate collection differs from an empty one");

            var clone = settings.Clone();
            clone.Should().NotBeSameAs(settings);
            clone.Should().Be(settings);
            clone.ClientCertificates.Should().BeNull();

            var hashCode = settings.GetHashCode();
            settings.Freeze().Should().BeSameAs(settings);
            settings.GetHashCode().Should().Be(hashCode);
            Record.Exception(() => settings.ClientCertificates = null).Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => settings.ServerCertificateValidationCallback = null).Should().BeOfType<InvalidOperationException>();
            settings.Clone().ClientCertificates = null; // a clone is not frozen
        }

        // ---- MongoIdentityEvidence family ----

        private static void AssertObjectEqualsAndOperatorsAcceptNull(Type type, Type operatorType)
        {
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.Equals(object)");
            foreach (var name in new[] { "op_Equality", "op_Inequality" })
            {
                var op = Method(operatorType, name, operatorType, operatorType);
                Param(op, 0).WriteState.Should().Be(NullabilityState.Nullable);
                Param(op, 1).WriteState.Should().Be(NullabilityState.Nullable);
            }
        }

        [Fact]
        public void MongoIdentityEvidence_equality_members_should_accept_null()
        {
            AssertObjectEqualsAndOperatorsAcceptNull(typeof(MongoIdentityEvidence), typeof(MongoIdentityEvidence));
            AssertObjectEqualsAndOperatorsAcceptNull(typeof(PasswordEvidence), typeof(MongoIdentityEvidence));
            AssertObjectEqualsAndOperatorsAcceptNull(typeof(ExternalEvidence), typeof(MongoIdentityEvidence));

            MongoIdentityEvidence password = new PasswordEvidence("p");
            MongoIdentityEvidence external = new ExternalEvidence();
            MongoIdentityEvidence nullEvidence = null;
            password.Equals((object)null).Should().BeFalse();
            external.Equals((object)null).Should().BeFalse();
            (password == null).Should().BeFalse();
            (null == external).Should().BeFalse();
            (password != null).Should().BeTrue();
            (nullEvidence == null).Should().BeTrue();
            password.Equals(external).Should().BeFalse();
            external.Equals(password).Should().BeFalse();
            external.Equals(new ExternalEvidence()).Should().BeTrue();
            external.GetHashCode().Should().Be(new ExternalEvidence().GetHashCode());
        }

        [Fact]
        public void PasswordEvidence_members_should_be_non_null_and_the_constructors_guarded()
        {
            var type = typeof(PasswordEvidence);
            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, typeof(System.Security.SecureString)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(PasswordEvidence.SecurePassword)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(PasswordEvidence.ToInsecureString))).ReadState.Should().Be(NullabilityState.NotNull);

            AssertThrowsArgumentNull("password", () => new PasswordEvidence((string)null));
            AssertThrowsArgumentNull("password", () => new PasswordEvidence((System.Security.SecureString)null));

            var evidence = new PasswordEvidence("pwd");
            evidence.SecurePassword.Should().NotBeNull();
            evidence.SecurePassword.IsReadOnly().Should().BeTrue();
            evidence.ToInsecureString().Should().Be("pwd");
            new PasswordEvidence("").ToInsecureString().Should().Be("", "an empty password is allowed");

            var secure = new System.Security.SecureString();
            secure.AppendChar('p');
            secure.AppendChar('w');
            secure.AppendChar('d');
            var fromSecure = new PasswordEvidence(secure);
            fromSecure.SecurePassword.Should().NotBeSameAs(secure, "the constructor copies the secure string");
            fromSecure.Equals(evidence).Should().BeTrue();
            fromSecure.GetHashCode().Should().Be(evidence.GetHashCode());
            evidence.Equals(new PasswordEvidence("other")).Should().BeFalse();
        }

        // ---- MongoIdentity hierarchy ----

        [Fact]
        public void MongoIdentity_Source_should_be_non_null_and_Username_nullable()
        {
            var type = typeof(MongoIdentity);
            Property(type, nameof(MongoIdentity.Source)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoIdentity.Username)).ReadState.Should().Be(NullabilityState.Nullable);
            var ctor = Constructor(type, typeof(string), typeof(string), typeof(bool));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.Nullable, "null is allowed when allowNullUsername is true");
            AssertEqualityMembersAcceptNull(type);

            // a null username is legal for the AWS, OIDC and X509 identities
            var aws = new MongoExternalAwsIdentity();
            aws.Source.Should().Be("$external");
            aws.Username.Should().BeNull();
            new MongoOidcIdentity().Username.Should().BeNull();
            new MongoOidcIdentity(null).Username.Should().BeNull();
            new MongoOidcIdentity("u").Username.Should().Be("u");
            new MongoX509Identity(null).Username.Should().BeNull();
            new MongoX509Identity("CN=u").Username.Should().Be("CN=u");
        }

        [Fact]
        public void MongoIdentity_subclass_constructors_should_have_the_expected_shapes_and_guards()
        {
            var internalCtor = Constructor(typeof(MongoInternalIdentity), typeof(string), typeof(string));
            Param(internalCtor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(internalCtor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(MongoExternalIdentity), typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var externalCtor = Constructor(typeof(MongoExternalIdentity), typeof(string), typeof(string));
            Param(externalCtor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(externalCtor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(MongoOidcIdentity), typeof(string)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Constructor(typeof(MongoX509Identity), typeof(string)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            AssertThrowsArgumentNull("source", () => new MongoInternalIdentity(null, "u"));
            AssertThrowsArgumentNull("username", () => new MongoInternalIdentity("db", null));
            AssertThrowsArgumentNull("username", () => new MongoExternalIdentity(null));
            AssertThrowsArgumentNull("source", () => new MongoExternalIdentity(null, "u"));
            AssertThrowsArgumentNull("username", () => new MongoExternalIdentity("$external", null));

            var external = new MongoExternalIdentity("u");
            external.Source.Should().Be("$external");
            external.Username.Should().Be("u");
            var internalIdentity = new MongoInternalIdentity("db", "u");
            internalIdentity.Source.Should().Be("db");
            internalIdentity.Username.Should().Be("u");
        }

        [Fact]
        public void MongoIdentity_equality_should_handle_null_and_null_usernames()
        {
            var identity = new MongoInternalIdentity("db", "u");
            MongoIdentity nullIdentity = null;
            identity.Equals((object)null).Should().BeFalse();
            identity.Equals((MongoIdentity)null).Should().BeFalse();
            (identity == null).Should().BeFalse();
            (null == identity).Should().BeFalse();
            (identity != null).Should().BeTrue();
            (nullIdentity == null).Should().BeTrue();
            identity.Equals(new MongoInternalIdentity("db", "u")).Should().BeTrue();
            identity.GetHashCode().Should().Be(new MongoInternalIdentity("db", "u").GetHashCode());
            identity.Equals(new MongoExternalIdentity("db", "u")).Should().BeFalse("the identity types differ");

            // null usernames compare equal and hash without throwing
            (new MongoX509Identity(null) == new MongoX509Identity(null)).Should().BeTrue();
            new MongoX509Identity(null).GetHashCode().Should().Be(new MongoX509Identity(null).GetHashCode());
            new MongoX509Identity(null).Equals(new MongoX509Identity("u")).Should().BeFalse();
            new MongoExternalAwsIdentity().Equals(new MongoExternalAwsIdentity()).Should().BeTrue();
        }

        // ---- MongoCredential ----

        private sealed class StubOidcCallback : IOidcCallback
        {
            public OidcAccessToken GetOidcAccessToken(OidcCallbackParameters parameters, System.Threading.CancellationToken cancellationToken)
                => new OidcAccessToken("token", null);

            public System.Threading.Tasks.Task<OidcAccessToken> GetOidcAccessTokenAsync(OidcCallbackParameters parameters, System.Threading.CancellationToken cancellationToken)
                => System.Threading.Tasks.Task.FromResult(GetOidcAccessToken(parameters, cancellationToken));
        }

        [Fact]
        public void MongoCredential_members_should_have_the_expected_nullability()
        {
            var type = typeof(MongoCredential);
            var ctor = Constructor(type, typeof(string), typeof(MongoIdentity), typeof(MongoIdentityEvidence));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable, "a null mechanism means the default mechanism");
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoCredential.Evidence)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoCredential.Identity)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoCredential.Source)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoCredential.Mechanism)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(MongoCredential.Username)).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(object.ToString))).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualityMembersAcceptNull(type);

            var identity = new MongoInternalIdentity("db", "u");
            var evidence = new PasswordEvidence("p");
            AssertThrowsArgumentNull("identity", () => new MongoCredential("SCRAM-SHA-256", null, evidence));
            AssertThrowsArgumentNull("evidence", () => new MongoCredential("SCRAM-SHA-256", identity, null));
            var credential = new MongoCredential(null, identity, evidence);
            credential.Mechanism.Should().BeNull();
            credential.Identity.Should().BeSameAs(identity);
            credential.Evidence.Should().BeSameAs(evidence);
            credential.Source.Should().Be("db");
            credential.Username.Should().Be("u");
            credential.ToString().Should().Be("MongoCredential");
        }

        [Fact]
        public void MongoCredential_factory_methods_should_have_the_expected_shapes()
        {
            var type = typeof(MongoCredential);
            foreach (var passwordType in new[] { typeof(string), typeof(System.Security.SecureString) })
            {
                foreach (var name in new[] { nameof(MongoCredential.CreateCredential), nameof(MongoCredential.CreatePlainCredential) })
                {
                    var factory = Method(type, name, typeof(string), typeof(string), passwordType);
                    Param(factory, 0).WriteState.Should().Be(NullabilityState.Nullable, $"{name}: a null database name selects the default source");
                    Param(factory, 1).WriteState.Should().Be(NullabilityState.NotNull, name);
                    Param(factory, 2).WriteState.Should().Be(NullabilityState.NotNull, name);
                    Return(factory).ReadState.Should().Be(NullabilityState.NotNull, name);
                }
                var gssapiWithPassword = Method(type, nameof(MongoCredential.CreateGssapiCredential), typeof(string), passwordType);
                Param(gssapiWithPassword, 0).WriteState.Should().Be(NullabilityState.NotNull);
                Param(gssapiWithPassword, 1).WriteState.Should().Be(NullabilityState.NotNull);
            }
            Param(Method(type, nameof(MongoCredential.CreateGssapiCredential), typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var x509 = Method(type, nameof(MongoCredential.CreateMongoX509Credential), typeof(string));
            Param(x509, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(x509).ReadState.Should().Be(NullabilityState.NotNull);
            var oidcCallback = Method(type, nameof(MongoCredential.CreateOidcCredential), typeof(IOidcCallback), typeof(string));
            Param(oidcCallback, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(oidcCallback, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Return(oidcCallback).ReadState.Should().Be(NullabilityState.NotNull);
            var oidcEnvironment = Method(type, nameof(MongoCredential.CreateOidcCredential), typeof(string), typeof(string));
            Param(oidcEnvironment, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(oidcEnvironment, 1).WriteState.Should().Be(NullabilityState.Nullable);

            // internal factories feed MongoUrl and the OIDC helpers with absent pieces
            var raw = Method(type, nameof(MongoCredential.CreateRawOidcCredential), typeof(string));
            Param(raw, 0).WriteState.Should().Be(NullabilityState.Nullable);
            var fromComponents = Method(type, nameof(MongoCredential.FromComponents), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string));
            for (var i = 0; i < 5; i++)
            {
                Param(fromComponents, i).WriteState.Should().Be(NullabilityState.Nullable, $"FromComponents parameter {i}");
            }
            var toAuthenticator = Method(type, nameof(MongoCredential.ToAuthenticator), typeof(IReadOnlyList<System.Net.EndPoint>), typeof(ServerApi));
            Param(toAuthenticator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(toAuthenticator, 1).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void MongoCredential_factory_methods_should_default_and_guard_as_before()
        {
            var defaultCredential = MongoCredential.CreateCredential(null, "u", "p");
            defaultCredential.Mechanism.Should().BeNull();
            defaultCredential.Source.Should().Be("admin");
            defaultCredential.Identity.Should().BeOfType<MongoInternalIdentity>();
            defaultCredential.Evidence.Should().Be(new PasswordEvidence("p"));
            MongoCredential.CreateCredential("db", "u", "p").Source.Should().Be("db");
            AssertThrowsArgumentNull("username", () => MongoCredential.CreateCredential("db", null, "p"));
            AssertThrowsArgumentNull("password", () => MongoCredential.CreateCredential("db", "u", (string)null));
            AssertThrowsArgumentNull("password", () => MongoCredential.CreateCredential("db", "u", (System.Security.SecureString)null));

            var plain = MongoCredential.CreatePlainCredential(null, "u", "p");
            plain.Mechanism.Should().Be("PLAIN");
            plain.Source.Should().Be("$external");
            plain.Identity.Should().BeOfType<MongoExternalIdentity>();
            MongoCredential.CreatePlainCredential("db", "u", "p").Identity.Should().BeOfType<MongoInternalIdentity>();
            AssertThrowsArgumentNull("username", () => MongoCredential.CreatePlainCredential("db", null, "p"));
            AssertThrowsArgumentNull("password", () => MongoCredential.CreatePlainCredential("db", "u", (string)null));

            var gssapi = MongoCredential.CreateGssapiCredential("u");
            gssapi.Mechanism.Should().Be("GSSAPI");
            gssapi.Source.Should().Be("$external");
            gssapi.Evidence.Should().BeOfType<ExternalEvidence>();
            MongoCredential.CreateGssapiCredential("u", "p").Evidence.Should().BeOfType<PasswordEvidence>();
            AssertThrowsArgumentNull("username", () => MongoCredential.CreateGssapiCredential(null));
            AssertThrowsArgumentNull("username", () => MongoCredential.CreateGssapiCredential(null, "p"));
            AssertThrowsArgumentNull("password", () => MongoCredential.CreateGssapiCredential("u", (string)null));

            var x509 = MongoCredential.CreateMongoX509Credential();
            x509.Mechanism.Should().Be("MONGODB-X509");
            x509.Source.Should().Be("$external");
            x509.Username.Should().BeNull();
            x509.Evidence.Should().BeOfType<ExternalEvidence>();

            var callback = new StubOidcCallback();
            var oidc = MongoCredential.CreateOidcCredential(callback);
            oidc.Mechanism.Should().Be("MONGODB-OIDC");
            oidc.Username.Should().BeNull();
            oidc.Identity.Should().BeOfType<MongoOidcIdentity>();
            oidc.GetMechanismProperty<IOidcCallback>("OIDC_CALLBACK", null).Should().BeSameAs(callback);
            MongoCredential.CreateOidcCredential(callback, "principal").Username.Should().Be("principal");
            var environment = MongoCredential.CreateOidcCredential("azure", "user");
            environment.Username.Should().Be("user");
            environment.GetMechanismProperty<string>("ENVIRONMENT", null).Should().Be("azure");

            // unchanged: the OIDC factories do not guard; a null callback/environment is stored and only rejected
            // when the authenticator is configured (OidcConfiguration cannot read it as the expected type)
            MongoCredential.CreateOidcCredential((IOidcCallback)null).GetMechanismProperty<IOidcCallback>("OIDC_CALLBACK", callback).Should().BeNull();
        }

        [Fact]
        public void MongoCredential_mechanism_properties_should_be_non_null_and_round_trip()
        {
            var type = typeof(MongoCredential);
            var with = Method(type, nameof(MongoCredential.WithMechanismProperty), typeof(string), typeof(object));
            Param(with, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(with, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            var get = type.GetMethod(nameof(MongoCredential.GetMechanismProperty));
            Param(get, 0).WriteState.Should().Be(NullabilityState.NotNull);
            // T carries its own nullability: no [MaybeNull]/[AllowNull] on the generic return or default value
            // (bare type-parameter nullability itself is not asserted: reflection reports it as Unknown on some TFMs)
            get.ReturnParameter.GetCustomAttribute<MaybeNullAttribute>().Should().BeNull();
            get.GetParameters()[1].GetCustomAttribute<AllowNullAttribute>().Should().BeNull();

            var credential = MongoCredential.CreateGssapiCredential("u");
            credential.GetMechanismProperty("SERVICE_NAME", "mongodb").Should().Be("mongodb");
            var withServiceName = credential.WithMechanismProperty("SERVICE_NAME", "other");
            withServiceName.Should().NotBeSameAs(credential);
            withServiceName.GetMechanismProperty("SERVICE_NAME", "mongodb").Should().Be("other");
            credential.GetMechanismProperty("SERVICE_NAME", "mongodb").Should().Be("mongodb", "WithMechanismProperty copies");
            withServiceName.WithMechanismProperty("SERVICE_NAME", "third").GetMechanismProperty("SERVICE_NAME", "x").Should().Be("third", "an existing key is overwritten");
            withServiceName.WithMechanismProperty("CANONICALIZE_HOST_NAME", true).GetMechanismProperty("CANONICALIZE_HOST_NAME", false).Should().BeTrue();
            credential.GetMechanismProperty("MISSING", 5).Should().Be(5);

            AssertThrowsArgumentNull("key", () => credential.GetMechanismProperty<string>(null, "d"));
            AssertThrowsArgumentNull("key", () => credential.WithMechanismProperty(null, "v"));
        }

        [Fact]
        public void MongoCredential_equality_should_handle_null_and_compare_mechanism_properties()
        {
            var credential = MongoCredential.CreateCredential("db", "u", "p");
            MongoCredential nullCredential = null;
            credential.Equals((object)null).Should().BeFalse();
            credential.Equals((MongoCredential)null).Should().BeFalse();
            (credential == null).Should().BeFalse();
            (null == credential).Should().BeFalse();
            (credential != null).Should().BeTrue();
            (nullCredential == null).Should().BeTrue();

            var same = MongoCredential.CreateCredential("db", "u", "p");
            credential.Equals(same).Should().BeTrue("a null mechanism compares equal");
            credential.GetHashCode().Should().Be(same.GetHashCode());
            credential.Equals(MongoCredential.CreateCredential("db", "u", "other")).Should().BeFalse();
            credential.Equals(MongoCredential.CreatePlainCredential("db", "u", "p")).Should().BeFalse();

            var ab = credential.WithMechanismProperty("A", "1").WithMechanismProperty("B", "2");
            var ba = credential.WithMechanismProperty("B", "2").WithMechanismProperty("A", "1");
            ab.Equals(ba).Should().BeTrue("mechanism properties compare independent of insertion order");
            ab.GetHashCode().Should().NotBe(0);
            ab.Equals(credential).Should().BeFalse();

            var x509 = MongoCredential.CreateMongoX509Credential();
            x509.Equals(MongoCredential.CreateMongoX509Credential(null)).Should().BeTrue("null usernames compare equal");
            x509.GetHashCode().Should().Be(MongoCredential.CreateMongoX509Credential().GetHashCode());
        }
    }
}
#endif
