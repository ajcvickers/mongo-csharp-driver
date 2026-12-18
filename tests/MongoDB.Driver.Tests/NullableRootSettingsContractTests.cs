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
using System.Threading;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Authentication.Oidc;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using Moq;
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

        // ---- MongoUrl ----
        // (MongoUrl.Create and MongoUrlBuilder.ToMongoUrl populate the static URL cache, so their behavior is not exercised here.)

        private static readonly string[] __mongoUrlOptionalReferenceMembers =
        {
            nameof(MongoUrl.ApplicationName), nameof(MongoUrl.AuthenticationMechanism), nameof(MongoUrl.AuthenticationSource),
            nameof(MongoUrl.DatabaseName), nameof(MongoUrl.Password), nameof(MongoUrl.ProxyHost), nameof(MongoUrl.ProxyUsername),
            nameof(MongoUrl.ProxyPassword), nameof(MongoUrl.ReadPreference), nameof(MongoUrl.ReplicaSetName), nameof(MongoUrl.Server),
            nameof(MongoUrl.SrvAllowedHostsSuffix), nameof(MongoUrl.Username), nameof(MongoUrl.W)
        };

        [Fact]
        public void MongoUrl_members_should_have_the_expected_nullability()
        {
            var type = typeof(MongoUrl);
            foreach (var name in __mongoUrlOptionalReferenceMembers)
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, $"MongoUrl.{name} is null when absent from the URL");
            }
            foreach (var name in new[] { nameof(MongoUrl.AuthenticationMechanismProperties), nameof(MongoUrl.Compressors), nameof(MongoUrl.Servers), nameof(MongoUrl.SrvServiceName), nameof(MongoUrl.Url) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, $"MongoUrl.{name}");
            }
            var properties = Property(type, nameof(MongoUrl.AuthenticationMechanismProperties));
            properties.GenericTypeArguments[0].GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            properties.GenericTypeArguments[0].GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoUrl.Servers)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoUrl.Compressors)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var create = Method(type, nameof(MongoUrl.Create), typeof(string));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(MongoUrl.GetCredential))).ReadState.Should().Be(NullabilityState.Nullable, "no credential without authentication settings");
            Return(Method(type, nameof(MongoUrl.GetWriteConcern), typeof(bool))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(MongoUrl.Resolve), typeof(System.Threading.CancellationToken))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(MongoUrl.Resolve), typeof(bool), typeof(System.Threading.CancellationToken))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(MongoUrl.ResolveAsync), typeof(System.Threading.CancellationToken))).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(MongoUrl.ResolveAsync), typeof(bool), typeof(System.Threading.CancellationToken))).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(object.ToString))).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualityMembersAcceptNull(type);
        }

        [Fact]
        public void MongoUrl_should_report_absent_pieces_as_null()
        {
            var url = new MongoUrl("mongodb://localhost");
            foreach (var name in __mongoUrlOptionalReferenceMembers.Where(n => n != nameof(MongoUrl.Server)))
            {
                typeof(MongoUrl).GetProperty(name).GetValue(url).Should().BeNull($"MongoUrl.{name} is absent");
            }
            url.Server.Should().Be(new MongoServerAddress("localhost"));
            url.Servers.Should().Equal(new MongoServerAddress("localhost"));
            url.Compressors.Should().BeEmpty();
            url.AuthenticationMechanismProperties.Should().BeEmpty();
            url.SrvServiceName.Should().Be("mongodb");
            url.HasAuthenticationSettings.Should().BeFalse();
            url.GetCredential().Should().BeNull();
            url.GetWriteConcern(true).Should().Be(WriteConcern.Acknowledged);
            url.GetWriteConcern(false).Should().Be(WriteConcern.Unacknowledged);
            url.IsResolved.Should().BeTrue();
            url.Resolve().Should().BeSameAs(url);
            url.ResolveAsync().GetAwaiter().GetResult().Should().BeSameAs(url);
            url.Url.Should().Be("mongodb://localhost");
            url.ToString().Should().Be("mongodb://localhost");

            AssertThrowsArgumentNull("connectionString", () => new MongoUrl((string)null));
            Record.Exception(() => MongoUrl.Create(null)).Should().BeOfType<ArgumentNullException>("the cache lookup rejects a null key before anything is cached");
        }

        [Fact]
        public void MongoUrl_should_parse_present_pieces_and_round_trip()
        {
            const string connectionString = "mongodb://u:p@h1:27018,h2/db?authMechanism=SCRAM-SHA-256&authSource=admin&appname=app&replicaSet=rs&readPreference=secondary&w=2&proxyHost=proxy&proxyUsername=pu&proxyPassword=pp";
            var url = new MongoUrl(connectionString);
            url.Username.Should().Be("u");
            url.Password.Should().Be("p");
            url.DatabaseName.Should().Be("db");
            url.AuthenticationMechanism.Should().Be("SCRAM-SHA-256");
            url.AuthenticationSource.Should().Be("admin");
            url.ApplicationName.Should().Be("app");
            url.ReplicaSetName.Should().Be("rs");
            url.ReadPreference.ReadPreferenceMode.Should().Be(ReadPreferenceMode.Secondary);
            url.W.Should().Be(new WriteConcern.WCount(2));
            url.ProxyHost.Should().Be("proxy");
            url.ProxyUsername.Should().Be("pu");
            url.ProxyPassword.Should().Be("pp");
            url.Servers.Should().Equal(new MongoServerAddress("h1", 27018), new MongoServerAddress("h2"));
            Record.Exception(() => url.Server).Should().BeOfType<InvalidOperationException>("Server is the single server (Enumerable.Single)");
            url.HasAuthenticationSettings.Should().BeTrue();
            var credential = url.GetCredential();
            credential.Should().NotBeNull();
            credential.Username.Should().Be("u");
            credential.Source.Should().Be("admin");
            url.GetWriteConcern(true).W.Should().Be(new WriteConcern.WCount(2));

            var reparsed = new MongoUrl(url.Url);
            reparsed.Url.Should().Be(url.Url, "Url is the canonical form");
            reparsed.Equals(url).Should().BeTrue();
            reparsed.GetHashCode().Should().Be(url.GetHashCode());
            url.ToString().Should().NotContain(":p@", "ToString is redacted");
            var x509 = new MongoUrl("mongodb://localhost/?authMechanism=MONGODB-X509").GetCredential();
            x509.Should().NotBeNull("a mechanism alone is an authentication setting");
            x509.Username.Should().BeNull("absent URL pieces reach the credential factory as null");
        }

        [Fact]
        public void MongoUrl_equality_should_handle_null()
        {
            var url = new MongoUrl("mongodb://localhost/db");
            MongoUrl nullUrl = null;
            url.Equals((object)null).Should().BeFalse();
            url.Equals((MongoUrl)null).Should().BeFalse();
            (url == null).Should().BeFalse();
            (null == url).Should().BeFalse();
            (url != null).Should().BeTrue();
            (nullUrl == null).Should().BeTrue();
            url.Equals(new MongoUrl("mongodb://localhost/db")).Should().BeTrue();
            url.Equals((object)new MongoUrl("mongodb://localhost/db")).Should().BeTrue();
            url.Equals(new MongoUrl("mongodb://localhost/other")).Should().BeFalse();
        }

        [Fact]
        public void MongoUrl_Resolve_of_an_unresolved_url_without_original_text_should_throw_as_before()
        {
            // An unresolved instance built by the internal constructor (as Resolve(resolveHosts: false) does for an SRV URL)
            // has no original URL text: Resolve passes null to ConnectionString, which throws (unchanged, pass-through `!`).
            var unresolved = new MongoUrl(new MongoUrlBuilder("mongodb+srv://host.example.com"));
            unresolved.IsResolved.Should().BeFalse();
            AssertThrowsArgumentNull("connectionString", () => unresolved.Resolve());
            AssertThrowsArgumentNull("connectionString", () => unresolved.ResolveAsync().GetAwaiter().GetResult());
            new MongoUrl("mongodb+srv://host.example.com").IsResolved.Should().BeFalse();
        }

        // ---- MongoUrlBuilder ----

        private static readonly string[] __mongoUrlBuilderOptionalReferenceMembers =
        {
            nameof(MongoUrlBuilder.ApplicationName), nameof(MongoUrlBuilder.AuthenticationMechanism), nameof(MongoUrlBuilder.AuthenticationSource),
            nameof(MongoUrlBuilder.Compressors), nameof(MongoUrlBuilder.DatabaseName), nameof(MongoUrlBuilder.Password),
            nameof(MongoUrlBuilder.ReadPreference), nameof(MongoUrlBuilder.ReplicaSetName), nameof(MongoUrlBuilder.Server),
            nameof(MongoUrlBuilder.Servers), nameof(MongoUrlBuilder.SrvAllowedHostsSuffix), nameof(MongoUrlBuilder.Username), nameof(MongoUrlBuilder.W)
        };

        [Fact]
        public void MongoUrlBuilder_members_should_have_the_expected_nullability()
        {
            var type = typeof(MongoUrlBuilder);
            foreach (var name in __mongoUrlBuilderOptionalReferenceMembers)
            {
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.Nullable, $"MongoUrlBuilder.{name} getter");
                property.WriteState.Should().Be(NullabilityState.Nullable, $"MongoUrlBuilder.{name} setter");
            }
            foreach (var name in new[] { nameof(MongoUrlBuilder.ProxyHost), nameof(MongoUrlBuilder.ProxyUsername), nameof(MongoUrlBuilder.ProxyPassword) })
            {
                // null until set, but the setter guards ([DisallowNull])
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.Nullable, $"MongoUrlBuilder.{name} getter");
                property.WriteState.Should().Be(NullabilityState.NotNull, $"MongoUrlBuilder.{name} setter");
            }
            foreach (var name in new[] { nameof(MongoUrlBuilder.AuthenticationMechanismProperties), nameof(MongoUrlBuilder.SrvServiceName) })
            {
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.NotNull, $"MongoUrlBuilder.{name} getter");
                property.WriteState.Should().Be(NullabilityState.NotNull, $"MongoUrlBuilder.{name} setter");
            }
            Property(type, nameof(MongoUrlBuilder.Servers)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoUrlBuilder.Compressors)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(MongoUrlBuilder.Parse), typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(MongoUrlBuilder.ToMongoUrl))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(MongoUrlBuilder.GetWriteConcern), typeof(bool))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(object.ToString))).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void MongoUrlBuilder_should_default_accept_null_and_guard_as_before()
        {
            var builder = new MongoUrlBuilder();
            foreach (var name in __mongoUrlBuilderOptionalReferenceMembers.Where(n => n != nameof(MongoUrlBuilder.AuthenticationMechanism) && n != nameof(MongoUrlBuilder.Compressors) && n != nameof(MongoUrlBuilder.Server) && n != nameof(MongoUrlBuilder.Servers)))
            {
                typeof(MongoUrlBuilder).GetProperty(name).GetValue(builder).Should().BeNull($"MongoUrlBuilder.{name} defaults to null");
            }
            builder.AuthenticationMechanism.Should().Be(MongoDefaults.AuthenticationMechanism);
            builder.ProxyHost.Should().BeNull();
            builder.ProxyUsername.Should().BeNull();
            builder.ProxyPassword.Should().BeNull();
            builder.Compressors.Should().BeEmpty();
            builder.Server.Should().Be(new MongoServerAddress("localhost"));
            builder.AuthenticationMechanismProperties.Should().BeEmpty();
            builder.SrvServiceName.Should().Be("mongodb");
            builder.GetWriteConcern(true).Should().Be(WriteConcern.Acknowledged);
            builder.ToString().Should().Be("mongodb://localhost");

            // the optional members accept null (and the URL omits them)
            builder.ApplicationName = "app";
            builder.ApplicationName = null;
            builder.DatabaseName = null;
            builder.ReadPreference = null;
            builder.W = null;
            builder.SrvAllowedHostsSuffix = null;
            builder.Compressors = null;
            builder.ToString().Should().Be("mongodb://localhost");
            builder.Server = null;
            builder.Servers.Should().BeNull("a null Server clears the server list");
            builder.Server.Should().BeNull();
            builder.ToString().Should().Be("mongodb://");
            builder.Servers = new[] { new MongoServerAddress("h1"), new MongoServerAddress("h2", 27018) };
            builder.ToString().Should().Be("mongodb://h1,h2:27018");
            builder.Servers = null;
            builder.Server.Should().BeNull();

            // guarded setters and parse
            AssertThrowsArgumentNull("value", () => builder.AuthenticationMechanismProperties = null);
            AssertThrowsArgumentNull("ProxyHost", () => builder.ProxyHost = null);
            AssertThrowsArgumentNull("ProxyUsername", () => builder.ProxyUsername = null);
            AssertThrowsArgumentNull("ProxyPassword", () => builder.ProxyPassword = null);
            AssertThrowsArgumentNull("SrvServiceName", () => builder.SrvServiceName = null);
            AssertThrowsArgumentNull("connectionString", () => builder.Parse(null));
            AssertThrowsArgumentNull("connectionString", () => new MongoUrlBuilder((string)null));
        }

        [Fact]
        public void MongoUrlBuilder_should_round_trip_parsed_pieces()
        {
            const string connectionString = "mongodb://u:p@h1:27018,h2/db?authSource=admin&appname=app&replicaSet=rs&w=majority&proxyHost=proxy";
            var builder = new MongoUrlBuilder(connectionString);
            builder.Username.Should().Be("u");
            builder.Password.Should().Be("p");
            builder.DatabaseName.Should().Be("db");
            builder.AuthenticationSource.Should().Be("admin");
            builder.ApplicationName.Should().Be("app");
            builder.ReplicaSetName.Should().Be("rs");
            builder.W.Should().Be(WriteConcern.WValue.Parse("majority"));
            builder.ProxyHost.Should().Be("proxy");
            builder.Servers.Should().Equal(new MongoServerAddress("h1", 27018), new MongoServerAddress("h2"));
            builder.ToUnredactedString().Should().Be(new MongoUrl(connectionString).Url, "MongoUrl.Url is the builder's canonical form");
            new MongoUrlBuilder(builder.ToUnredactedString()).ToUnredactedString().Should().Be(builder.ToUnredactedString());
            builder.ToString().Should().NotContain(":p@", "ToString is redacted");

            builder.Parse("mongodb://localhost");
            builder.Username.Should().BeNull("Parse resets every piece from the new URL");
            builder.DatabaseName.Should().BeNull();
            builder.ProxyHost.Should().BeNull();
            builder.W.Should().BeNull();
        }

        // ---- MongoUrlTypeConverter ----

        [Fact]
        public void MongoUrlTypeConverter_should_follow_the_TypeConverter_nullability()
        {
            var type = typeof(MongoUrlTypeConverter);
            var canConvertFrom = Method(type, nameof(MongoUrlTypeConverter.CanConvertFrom), typeof(System.ComponentModel.ITypeDescriptorContext), typeof(Type));
            Param(canConvertFrom, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(canConvertFrom, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var convertFrom = Method(type, nameof(MongoUrlTypeConverter.ConvertFrom), typeof(System.ComponentModel.ITypeDescriptorContext), typeof(System.Globalization.CultureInfo), typeof(object));
            Param(convertFrom, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(convertFrom, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(convertFrom, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Return(convertFrom).ReadState.Should().Be(NullabilityState.Nullable, "TypeConverter.ConvertFrom returns object?");

            var converter = System.ComponentModel.TypeDescriptor.GetConverter(typeof(MongoUrl));
            converter.Should().BeOfType<MongoUrlTypeConverter>();
            converter.CanConvertFrom(null, typeof(string)).Should().BeTrue();
            converter.CanConvertFrom(null, typeof(int)).Should().BeFalse();
            converter.ConvertFrom(null, null, "mongodb://localhost").Should().BeOfType<MongoUrl>().Which.Url.Should().Be("mongodb://localhost");
            Record.Exception(() => converter.ConvertFrom(null, null, 5)).Should().BeOfType<NotSupportedException>();
        }

        // ---- MongoClientSettings ----
        // (FromUrl is exercised only with mongodb:// URLs, which need no DNS; no MongoClient or cluster is created.)

        private static readonly string[] __mongoClientSettingsOptionalReferenceMembers =
        {
            nameof(MongoClientSettings.ApplicationName), nameof(MongoClientSettings.AutoEncryptionOptions), nameof(MongoClientSettings.ClusterConfigurator),
            nameof(MongoClientSettings.Credential), nameof(MongoClientSettings.LibraryInfo), nameof(MongoClientSettings.LoggingSettings),
            nameof(MongoClientSettings.ReadEncoding), nameof(MongoClientSettings.ReplicaSetName), nameof(MongoClientSettings.ServerApi),
            nameof(MongoClientSettings.Socks5ProxySettings), nameof(MongoClientSettings.SrvAllowedHostsSuffix), nameof(MongoClientSettings.SslSettings),
            nameof(MongoClientSettings.TracingOptions), nameof(MongoClientSettings.TranslationOptions), nameof(MongoClientSettings.WriteEncoding)
        };

        private static readonly string[] __mongoClientSettingsRequiredReferenceMembers =
        {
            nameof(MongoClientSettings.Compressors), nameof(MongoClientSettings.ReadConcern), nameof(MongoClientSettings.ReadPreference),
            nameof(MongoClientSettings.Server), nameof(MongoClientSettings.Servers), nameof(MongoClientSettings.SrvServiceName),
            nameof(MongoClientSettings.WriteConcern)
        };

        [Fact]
        public void MongoClientSettings_members_should_have_the_expected_nullability()
        {
            var type = typeof(MongoClientSettings);
            foreach (var name in __mongoClientSettingsOptionalReferenceMembers)
            {
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.Nullable, $"MongoClientSettings.{name} getter");
                property.WriteState.Should().Be(NullabilityState.Nullable, $"MongoClientSettings.{name} setter");
            }
            foreach (var name in __mongoClientSettingsRequiredReferenceMembers)
            {
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.NotNull, $"MongoClientSettings.{name} getter");
                property.WriteState.Should().Be(NullabilityState.NotNull, $"MongoClientSettings.{name} setter");
            }
            Property(type, nameof(MongoClientSettings.Compressors)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoClientSettings.Servers)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "ClusterSource").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "SerializationDomain").ReadState.Should().Be(NullabilityState.NotNull);
            Field(type, nameof(MongoClientSettings.Extensions)).ReadState.Should().Be(NullabilityState.NotNull);

            var fromConnectionString = Method(type, nameof(MongoClientSettings.FromConnectionString), typeof(string));
            Param(fromConnectionString, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(fromConnectionString).ReadState.Should().Be(NullabilityState.NotNull);
            var fromUrl = Method(type, nameof(MongoClientSettings.FromUrl), typeof(MongoUrl));
            Param(fromUrl, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(fromUrl).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { nameof(MongoClientSettings.Clone), nameof(MongoClientSettings.Freeze), nameof(MongoClientSettings.FrozenCopy), nameof(object.ToString) })
            {
                Return(Method(type, name)).ReadState.Should().Be(NullabilityState.NotNull, $"MongoClientSettings.{name}");
            }
            AssertEqualityMembersAcceptNull(type);
        }

        [Fact]
        public void MongoClientSettings_should_default_accept_null_and_guard_as_before()
        {
            var settings = new MongoClientSettings();
            foreach (var name in __mongoClientSettingsOptionalReferenceMembers)
            {
                typeof(MongoClientSettings).GetProperty(name).GetValue(settings).Should().BeNull($"MongoClientSettings.{name} defaults to null");
            }
            settings.Compressors.Should().BeEmpty();
            settings.ReadConcern.Should().Be(ReadConcern.Default);
            settings.ReadPreference.Should().Be(ReadPreference.Primary);
            settings.WriteConcern.Should().Be(WriteConcern.Acknowledged);
            settings.Server.Should().Be(new MongoServerAddress("localhost"));
            settings.Servers.Should().Equal(new MongoServerAddress("localhost"));
            settings.SrvServiceName.Should().Be("mongodb");
            settings.ToString().Should().NotBeNull();

            // the optional members accept null
            settings.ApplicationName = "app";
            settings.ApplicationName = null;
            settings.Credential = MongoCredential.CreateCredential("admin", "u", "p");
            settings.Credential = null;
            settings.SslSettings = new SslSettings();
            settings.SslSettings = null;
            settings.SrvAllowedHostsSuffix = null;
            settings.ClusterConfigurator = null;
            settings.ServerApi = null;
            settings.Socks5ProxySettings = null;
            settings.LoggingSettings = null;
            settings.TracingOptions = null;
            settings.ReadEncoding = null;
            settings.WriteEncoding = null;
            settings.Equals(new MongoClientSettings()).Should().BeTrue();

            // the required members are guarded
            AssertThrowsArgumentNull("value", () => settings.ReadConcern = null);
            AssertThrowsArgumentNull("value", () => settings.ReadPreference = null);
            AssertThrowsArgumentNull("value", () => settings.WriteConcern = null);
            AssertThrowsArgumentNull("value", () => settings.Server = null);
            AssertThrowsArgumentNull("value", () => settings.Servers = null);
            AssertThrowsArgumentNull("SrvServiceName", () => settings.SrvServiceName = null);

            // Compressors is not guarded, but null is not a supported value: Equals throws (ToString and GetHashCode tolerate it)
            var withNullCompressors = new MongoClientSettings { Compressors = null };
            withNullCompressors.Compressors.Should().BeNull();
            Record.Exception(() => withNullCompressors.Equals(new MongoClientSettings())).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => withNullCompressors.GetHashCode()).Should().BeNull();
            withNullCompressors.ToString().Should().NotContain("Compressors=");

            AssertThrowsArgumentNull("connectionString", () => MongoClientSettings.FromConnectionString(null));
            Record.Exception(() => MongoClientSettings.FromUrl(null)).Should().BeOfType<NullReferenceException>("FromUrl dereferences the url unguarded (unchanged)");
        }

        [Fact]
        public void MongoClientSettings_clone_equality_and_freeze_should_handle_unset_members()
        {
            var settings = new MongoClientSettings();
            var clone = settings.Clone();
            clone.Should().NotBeSameAs(settings);
            clone.Equals(settings).Should().BeTrue();
            clone.GetHashCode().Should().Be(settings.GetHashCode());
            clone.ToString().Should().Be(settings.ToString());
            (clone == settings).Should().BeTrue();
            settings.Equals((object)null).Should().BeFalse();
            settings.Equals((MongoClientSettings)null).Should().BeFalse();
            (settings == null).Should().BeFalse();
            (null == settings).Should().BeFalse();
            (settings != null).Should().BeTrue();
            ((MongoClientSettings)null == null).Should().BeTrue();

            clone.Credential = MongoCredential.CreateCredential("admin", "u", "p");
            clone.Equals(settings).Should().BeFalse("a set credential differs from an unset one");
            settings.Equals(clone).Should().BeFalse();

            var unfrozenText = settings.ToString();
            var unfrozenHash = settings.GetHashCode();
            settings.IsFrozen.Should().BeFalse();
            settings.Freeze().Should().BeSameAs(settings);
            settings.IsFrozen.Should().BeTrue();
            settings.ToString().Should().Be(unfrozenText, "the frozen string representation is computed by Freeze");
            settings.GetHashCode().Should().Be(unfrozenHash);
            settings.FrozenCopy().Should().BeSameAs(settings);
            Record.Exception(() => settings.ApplicationName = "app").Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => settings.Credential = null).Should().BeOfType<InvalidOperationException>();

            var copy = clone.FrozenCopy();
            copy.Should().NotBeSameAs(clone);
            copy.IsFrozen.Should().BeTrue();
            clone.IsFrozen.Should().BeFalse();
            copy.Equals(clone).Should().BeTrue();
        }

        [Fact]
        public void MongoClientSettings_FromUrl_should_map_absent_pieces_to_null_and_present_pieces_to_values()
        {
            var empty = MongoClientSettings.FromConnectionString("mongodb://localhost");
            empty.ApplicationName.Should().BeNull();
            empty.Credential.Should().BeNull("no authentication settings");
            empty.ReplicaSetName.Should().BeNull();
            empty.Socks5ProxySettings.Should().BeNull();
            empty.SrvAllowedHostsSuffix.Should().BeNull();
            empty.SslSettings.Should().NotBeNull("certificate revocation checking is disabled by default");
            empty.SslSettings.CheckCertificateRevocation.Should().BeFalse();
            MongoClientSettings.FromConnectionString("mongodb://localhost/?tlsDisableCertificateRevocationCheck=false").SslSettings.Should().BeNull();
            empty.AutoEncryptionOptions.Should().BeNull();
            empty.LibraryInfo.Should().BeNull();
            empty.ReadEncoding.Should().BeNull();
            empty.WriteEncoding.Should().BeNull();
            empty.Compressors.Should().BeEmpty();
            empty.ReadPreference.Should().Be(ReadPreference.Primary);
            empty.SrvServiceName.Should().Be("mongodb");
            empty.Equals(MongoClientSettings.FromUrl(new MongoUrl("mongodb://localhost"))).Should().BeTrue();

            const string connectionString = "mongodb://u:p@h1:27018,h2/db?authSource=admin&appname=app&replicaSet=rs&readPreference=secondary&w=2&proxyHost=proxy&proxyUsername=pu&proxyPassword=pp&compressors=zlib&tlsDisableCertificateRevocationCheck=true";
            var settings = MongoClientSettings.FromConnectionString(connectionString);
            settings.ApplicationName.Should().Be("app");
            settings.ReplicaSetName.Should().Be("rs");
            settings.Credential.Should().NotBeNull();
            settings.Credential.Username.Should().Be("u");
            settings.Credential.Source.Should().Be("admin");
            settings.ReadPreference.ReadPreferenceMode.Should().Be(ReadPreferenceMode.Secondary);
            settings.WriteConcern.W.Should().Be(new WriteConcern.WCount(2));
            settings.Servers.Should().Equal(new MongoServerAddress("h1", 27018), new MongoServerAddress("h2"));
            settings.Socks5ProxySettings.Should().NotBeNull();
            settings.Socks5ProxySettings.Host.Should().Be("proxy");
            settings.Socks5ProxySettings.Authentication.Should().NotBeNull();
            settings.Compressors.Select(c => c.Type).Should().Equal(MongoDB.Driver.Compression.CompressorType.Zlib);
            settings.SslSettings.Should().NotBeNull();
            settings.SslSettings.CheckCertificateRevocation.Should().BeFalse();
            settings.Equals(MongoClientSettings.FromUrl(new MongoUrl(connectionString))).Should().BeTrue();
            settings.Clone().Equals(settings).Should().BeTrue();

            var proxyWithoutCredentials = MongoClientSettings.FromConnectionString("mongodb://localhost/?proxyHost=proxy");
            proxyWithoutCredentials.Socks5ProxySettings.Should().NotBeNull();
            proxyWithoutCredentials.Socks5ProxySettings.Host.Should().Be("proxy");
        }

        // ---- MongoDatabaseSettings and MongoCollectionSettings ----

        private static void AssertDatabaseOrCollectionSettingsNullability(Type type)
        {
            foreach (var name in new[] { nameof(MongoDatabaseSettings.ReadConcern), nameof(MongoDatabaseSettings.ReadPreference), nameof(MongoDatabaseSettings.WriteConcern) })
            {
                // null until set or until the defaults are applied, but the setter guards ([DisallowNull])
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.Nullable, $"{type.Name}.{name} getter");
                property.WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{name} setter");
            }
            foreach (var name in new[] { nameof(MongoDatabaseSettings.ReadEncoding), nameof(MongoDatabaseSettings.WriteEncoding) })
            {
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.Nullable, $"{type.Name}.{name} getter");
                property.WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.{name} setter");
            }
            Property(type, nameof(MongoDatabaseSettings.SerializerRegistry)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "SerializationDomain").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { nameof(MongoDatabaseSettings.Clone), nameof(MongoDatabaseSettings.Freeze), nameof(MongoDatabaseSettings.FrozenCopy), nameof(object.ToString) })
            {
                Return(Method(type, name)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{name}");
            }
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void MongoDatabaseSettings_and_MongoCollectionSettings_members_should_have_the_expected_nullability()
        {
            AssertDatabaseOrCollectionSettingsNullability(typeof(MongoDatabaseSettings));
            AssertDatabaseOrCollectionSettingsNullability(typeof(MongoCollectionSettings));
            Param(Method(typeof(MongoDatabaseSettings), "ApplyDefaultValues", typeof(IInheritableMongoClientSettings)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(MongoCollectionSettings), "ApplyDefaultValues", typeof(MongoDatabaseSettings)), 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void MongoDatabaseSettings_should_be_null_until_set_and_non_null_after_defaults()
        {
            var settings = new MongoDatabaseSettings();
            settings.ReadConcern.Should().BeNull("unset");
            settings.ReadPreference.Should().BeNull("unset");
            settings.WriteConcern.Should().BeNull("unset");
            settings.ReadEncoding.Should().BeNull();
            settings.WriteEncoding.Should().BeNull();
            settings.SerializerRegistry.Should().BeSameAs(BsonSerializer.SerializerRegistry, "an unset domain falls back to the default domain");
            settings.ToString().Should().NotBeNull();
            settings.Clone().Equals(settings).Should().BeTrue();
            settings.Clone().GetHashCode().Should().Be(settings.GetHashCode());
            settings.Equals(null).Should().BeFalse();

            AssertThrowsArgumentNull("value", () => settings.ReadConcern = null);
            AssertThrowsArgumentNull("value", () => settings.ReadPreference = null);
            AssertThrowsArgumentNull("value", () => settings.WriteConcern = null);
            settings.ReadEncoding = null;
            settings.WriteEncoding = null;

            settings.ApplyDefaultValues(new MongoClientSettings());
            settings.ReadConcern.Should().Be(ReadConcern.Default);
            settings.ReadPreference.Should().Be(ReadPreference.Primary);
            settings.WriteConcern.Should().Be(WriteConcern.Acknowledged);
            settings.ReadEncoding.Should().BeNull("the client's encoding is null and was set explicitly");

            var text = settings.ToString();
            settings.Freeze().Should().BeSameAs(settings);
            settings.ToString().Should().Be(text);
            settings.FrozenCopy().Should().BeSameAs(settings);
            Record.Exception(() => settings.ReadConcern = ReadConcern.Majority).Should().BeOfType<InvalidOperationException>();
            var frozenClone = settings.Clone();
            frozenClone.IsFrozen.Should().BeFalse();
            frozenClone.Freeze().Equals(settings).Should().BeTrue("two frozen settings compare their string representations");
        }

        [Fact]
        public void MongoCollectionSettings_should_be_null_until_set_and_non_null_after_defaults()
        {
            var settings = new MongoCollectionSettings();
            settings.ReadConcern.Should().BeNull("unset");
            settings.ReadPreference.Should().BeNull("unset");
            settings.WriteConcern.Should().BeNull("unset");
            settings.ReadEncoding.Should().BeNull();
            settings.WriteEncoding.Should().BeNull();
            settings.AssignIdOnInsert.Should().BeFalse("unset");
            settings.SerializerRegistry.Should().BeSameAs(BsonSerializer.SerializerRegistry, "an unset domain falls back to the default domain");
            settings.ToString().Should().NotBeNull();
            settings.Clone().Equals(settings).Should().BeTrue();
            settings.Clone().GetHashCode().Should().Be(settings.GetHashCode());
            settings.Equals(null).Should().BeFalse();

            AssertThrowsArgumentNull("value", () => settings.ReadConcern = null);
            AssertThrowsArgumentNull("value", () => settings.ReadPreference = null);
            AssertThrowsArgumentNull("value", () => settings.WriteConcern = null);
            settings.ReadEncoding = null;
            settings.WriteEncoding = null;

            // the database settings a collection inherits from have had their own defaults applied
            var databaseSettings = new MongoDatabaseSettings();
            databaseSettings.ApplyDefaultValues(new MongoClientSettings());
            databaseSettings.Freeze();
            settings.ApplyDefaultValues(databaseSettings);
            settings.ReadConcern.Should().Be(ReadConcern.Default);
            settings.ReadPreference.Should().Be(ReadPreference.Primary);
            settings.WriteConcern.Should().Be(WriteConcern.Acknowledged);
            settings.AssignIdOnInsert.Should().Be(MongoDefaults.AssignIdOnInsert);

            // a direct internal call with database settings whose defaults were never applied throws from the guarded setter (unchanged)
            AssertThrowsArgumentNull("value", () => new MongoCollectionSettings().ApplyDefaultValues(new MongoDatabaseSettings()));

            var text = settings.ToString();
            settings.Freeze().Should().BeSameAs(settings);
            settings.ToString().Should().Be(text);
            settings.FrozenCopy().Should().BeSameAs(settings);
            Record.Exception(() => settings.WriteConcern = WriteConcern.W1).Should().BeOfType<InvalidOperationException>();
            settings.Clone().Freeze().Equals(settings).Should().BeTrue("two frozen settings compare their string representations");
        }

        // ---- ClusterRegistry ----
        // (GetOrCreateCluster creates and registers a real cluster in the global registry, so only its annotations are asserted.)

        [Fact]
        public void ClusterRegistry_members_should_have_the_expected_nullability()
        {
            var type = typeof(ClusterRegistry);
            Property(type, nameof(ClusterRegistry.Instance)).ReadState.Should().Be(NullabilityState.NotNull);
            ClusterRegistry.Instance.Should().NotBeNull();
            ClusterRegistry.Instance.Should().BeSameAs(ClusterRegistry.Instance);

            var unregister = Method(type, nameof(ClusterRegistry.UnregisterAndDisposeCluster), typeof(MongoDB.Driver.Core.Clusters.ICluster));
            Param(unregister, 0).WriteState.Should().Be(NullabilityState.NotNull);
            AssertThrowsArgumentNull("cluster", () => ClusterRegistry.Instance.UnregisterAndDisposeCluster(null));

            var getOrCreate = Method(type, "GetOrCreateCluster", typeof(ClusterKey));
            Param(getOrCreate, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(getOrCreate).ReadState.Should().Be(NullabilityState.NotNull);
        }

        // ---- Client sessions ----

        private static ClientSessionHandle CreateClientSessionHandle(ClientSessionOptions options = null)
        {
            options ??= new ClientSessionOptions();
            var coreSession = new CoreSession(Mock.Of<IClusterInternal>(), new CoreServerSession(), options.ToCore());
            return new ClientSessionHandle(Mock.Of<IMongoClient>(), options, new CoreSessionHandle(coreSession));
        }

        [Fact]
        public void ClientSessionOptions_members_should_have_the_expected_nullability()
        {
            var type = typeof(ClientSessionOptions);
            foreach (var name in new[] { nameof(ClientSessionOptions.DefaultTransactionOptions), nameof(ClientSessionOptions.SnapshotTime) })
            {
                var property = Property(type, name);
                property.ReadState.Should().Be(NullabilityState.Nullable, $"{name} getter");
                property.WriteState.Should().Be(NullabilityState.Nullable, $"{name} setter");
            }
            type.GetProperty(nameof(ClientSessionOptions.CausalConsistency)).PropertyType.Should().Be(typeof(bool?));
            type.GetProperty(nameof(ClientSessionOptions.Snapshot)).PropertyType.Should().Be(typeof(bool));
            Return(Method(type, "ToCore", typeof(bool), typeof(int), typeof(bool))).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void ClientSessionOptions_should_default_to_unset_and_map_to_core_options()
        {
            var options = new ClientSessionOptions();
            options.CausalConsistency.Should().NotHaveValue();
            options.DefaultTransactionOptions.Should().BeNull();
            options.Snapshot.Should().BeFalse();
            options.SnapshotTime.Should().BeNull();

            var core = options.ToCore();
            core.IsCausallyConsistent.Should().BeTrue("unspecified causal consistency defaults to !Snapshot");
            core.DefaultTransactionOptions.Should().BeNull();
            core.IsSnapshot.Should().BeFalse();
            core.SnapshotTime.Should().BeNull();

            var transactionOptions = new TransactionOptions();
            var snapshotTime = new BsonTimestamp(1, 2);
            options = new ClientSessionOptions { DefaultTransactionOptions = transactionOptions, Snapshot = true, SnapshotTime = snapshotTime };
            core = options.ToCore(isImplicit: true);
            core.IsCausallyConsistent.Should().BeFalse();
            core.IsImplicit.Should().BeTrue();
            core.DefaultTransactionOptions.Should().BeSameAs(transactionOptions);
            core.IsSnapshot.Should().BeTrue();
            core.SnapshotTime.Should().BeSameAs(snapshotTime);

            options.DefaultTransactionOptions = null;
            options.SnapshotTime = null;
            options.DefaultTransactionOptions.Should().BeNull();
            options.SnapshotTime.Should().BeNull();
        }

        [Fact]
        public void IServerSession_members_should_have_the_expected_nullability()
        {
            var type = typeof(IServerSession);
            Property(type, nameof(IServerSession.Id)).ReadState.Should().Be(NullabilityState.NotNull);
            type.GetProperty(nameof(IServerSession.LastUsedAt)).PropertyType.Should().Be(typeof(DateTime?));

            // the only implementer forwards a pooled core server session, whose Id is always generated
            var coreServerSession = new CoreServerSession();
            var serverSession = new ServerSession(coreServerSession);
            serverSession.Id.Should().NotBeNull().And.BeSameAs(coreServerSession.Id);
            serverSession.LastUsedAt.Should().Be(coreServerSession.LastUsedAt);
            AssertThrowsArgumentNull("coreServerSession", () => new ServerSession(null));
        }

        [Fact]
        public void IClientSession_members_should_have_the_expected_nullability()
        {
            var type = typeof(IClientSession);
            foreach (var name in new[] { nameof(IClientSession.Client), nameof(IClientSession.Options), nameof(IClientSession.ServerSession), nameof(IClientSession.WrappedCoreSession) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            foreach (var name in new[] { nameof(IClientSession.ClusterTime), nameof(IClientSession.OperationTime) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            // IClientSession has no CurrentTransaction member to link (the transaction is WrappedCoreSession.CurrentTransaction),
            // so unlike ICoreSession.IsInTransaction it carries no MemberNotNullWhen attribute
            type.GetProperty(nameof(IClientSession.IsInTransaction)).GetCustomAttribute<MemberNotNullWhenAttribute>().Should().BeNull();

            Param(Method(type, nameof(IClientSession.AdvanceClusterTime), typeof(BsonDocument)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(IClientSession.AdvanceOperationTime), typeof(BsonTimestamp)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(IClientSession.StartTransaction), typeof(TransactionOptions)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { nameof(IClientSession.AbortTransactionAsync), nameof(IClientSession.CommitTransactionAsync) })
            {
                Return(Method(type, name, typeof(CancellationToken))).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            foreach (var name in new[] { nameof(IClientSession.WithTransaction), nameof(IClientSession.WithTransactionAsync) })
            {
                var method = type.GetMethod(name);
                var callback = Param(method, 0);
                callback.WriteState.Should().Be(NullabilityState.NotNull, $"{name} callback");
                callback.GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull, $"{name} callback session argument");
                Param(method, 1).WriteState.Should().Be(NullabilityState.Nullable, $"{name} transactionOptions");
            }
            // the async callback must return a Task (TResult itself is a bare type parameter: not asserted)
            Param(type.GetMethod(nameof(IClientSession.WithTransactionAsync)), 0).GenericTypeArguments[2].ReadState.Should().Be(NullabilityState.NotNull);
            Return(type.GetMethod(nameof(IClientSession.WithTransactionAsync))).ReadState.Should().Be(NullabilityState.NotNull);

            Return(Method(typeof(IClientSessionHandle), nameof(IClientSessionHandle.Fork))).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void ClientSessionHandle_should_report_absent_times_as_null_and_guard_as_before()
        {
            var options = new ClientSessionOptions();
            using var session = CreateClientSessionHandle(options);
            IClientSessionHandle subject = session;

            subject.Client.Should().NotBeNull();
            subject.Options.Should().BeSameAs(options);
            subject.WrappedCoreSession.Should().NotBeNull();
            subject.ServerSession.Should().NotBeNull();
            subject.ServerSession.Id.Should().NotBeNull();
            subject.ClusterTime.Should().BeNull("no operation has run yet");
            subject.OperationTime.Should().BeNull("no operation has run yet");
            subject.IsInTransaction.Should().BeFalse();
            subject.WrappedCoreSession.CurrentTransaction.Should().BeNull();

            AssertThrowsArgumentNull("newClusterTime", () => subject.AdvanceClusterTime(null));
            AssertThrowsArgumentNull("newOperationTime", () => subject.AdvanceOperationTime(null));
            var clusterTime = new BsonDocument("clusterTime", new BsonTimestamp(1, 1));
            var operationTime = new BsonTimestamp(1, 1);
            subject.AdvanceClusterTime(clusterTime);
            subject.AdvanceOperationTime(operationTime);
            subject.ClusterTime.Should().Be(clusterTime);
            subject.OperationTime.Should().Be(operationTime);

            AssertThrowsArgumentNull("callback", () => subject.WithTransaction<int>(null));
            AssertThrowsArgumentNull("callbackAsync", () => subject.WithTransactionAsync<int>(null));

            using var fork = subject.Fork();
            fork.Should().NotBeNull();
            fork.Options.Should().BeSameAs(options);
        }

        [Fact]
        public void IClientSessionExtensions_members_should_have_the_expected_nullability()
        {
            var type = typeof(IClientSessionExtensions);
            var getSnapshotTime = Method(type, nameof(IClientSessionExtensions.GetSnapshotTime), typeof(IClientSession));
            Param(getSnapshotTime, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(getSnapshotTime).ReadState.Should().Be(NullabilityState.Nullable);

            var getEffectiveReadPreference = Method(type, "GetEffectiveReadPreference", typeof(IClientSession), typeof(ReadPreference));
            Param(getEffectiveReadPreference, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getEffectiveReadPreference, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Return(getEffectiveReadPreference).ReadState.Should().Be(NullabilityState.NotNull);

            foreach (var (name, optionsType) in new[]
                {
                    ("AbortTransaction", typeof(AbortTransactionOptions)),
                    ("AbortTransactionAsync", typeof(AbortTransactionOptions)),
                    ("CommitTransaction", typeof(CommitTransactionOptions)),
                    ("CommitTransactionAsync", typeof(CommitTransactionOptions))
                })
            {
                var method = Method(type, name, typeof(IClientSession), optionsType, typeof(CancellationToken));
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
                Param(method, 1).WriteState.Should().Be(NullabilityState.Nullable, $"{name} options");
            }
        }

        [Fact]
        public void IClientSessionExtensions_should_return_null_snapshot_time_before_the_first_read_and_default_the_read_preference()
        {
            using (var snapshotSession = CreateClientSessionHandle(new ClientSessionOptions { Snapshot = true }))
            {
                snapshotSession.GetSnapshotTime().Should().BeNull("a snapshot session has no snapshot time until its first read");
            }

            var snapshotTime = new BsonTimestamp(5, 6);
            using (var snapshotSession = CreateClientSessionHandle(new ClientSessionOptions { Snapshot = true, SnapshotTime = snapshotTime }))
            {
                snapshotSession.GetSnapshotTime().Should().BeSameAs(snapshotTime);
            }

            using var session = CreateClientSessionHandle();
            Record.Exception(() => session.GetSnapshotTime()).Should().BeOfType<InvalidOperationException>();
            session.GetEffectiveReadPreference(null).Should().Be(ReadPreference.Primary);
            session.GetEffectiveReadPreference(ReadPreference.Secondary).Should().Be(ReadPreference.Secondary);

            // the CurrentTransaction! hybrid exception: a foreign IClientSession claiming a transaction its core session lacks throws as before
            var foreignSession = new Mock<IClientSessionHandle>();
            foreignSession.SetupGet(s => s.IsInTransaction).Returns(true);
            foreignSession.SetupGet(s => s.WrappedCoreSession).Returns(Mock.Of<ICoreSessionHandle>());
            Record.Exception(() => foreignSession.Object.GetEffectiveReadPreference(null)).Should().BeOfType<NullReferenceException>();

            // null options are tolerated: the call reaches the session, which has no transaction to abort
            Record.Exception(() => session.AbortTransaction((AbortTransactionOptions)null)).Should().BeOfType<InvalidOperationException>();
        }
    }
}
#endif
