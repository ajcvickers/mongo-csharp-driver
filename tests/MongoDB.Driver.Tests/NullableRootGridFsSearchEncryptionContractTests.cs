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
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Operations;
using MongoDB.Driver.Core.WireProtocol;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders;
using MongoDB.Driver.Encryption;
using MongoDB.Driver.GeoJsonObjectModel;
using MongoDB.Driver.GridFS;
using MongoDB.Driver.Search;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver GridFS, Atlas Search and Driver encryption types
    // (Pass 1m): annotations that encode a deliberate decision must be visible to consumers through reflection. These
    // tests never connect to a server (nothing here constructs a MongoClient with auto encryption) and register
    // nothing globally except the default-registry caches that normal driver use also fills (the registries under test are fresh instances).
    public class NullableRootGridFsSearchEncryptionContractTests
    {
        private static readonly NullabilityInfoContext s_context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            s_context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Param(MethodBase method, string name) =>
            s_context.Create(method.GetParameters().Single(p => p.Name == name));

        private static NullabilityInfo Return(MethodInfo method) =>
            s_context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                ?? type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(property);
        }

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(field);
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static, parameterTypes);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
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
        // and bare generic type parameters are skipped (an unconstrained type parameter reads as maybe-null on all TFMs, so there
        // is nothing to pin here).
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
                s_context.Create(parameter).ReadState.Should().Be(expected, $"{method.DeclaringType.Name}.{method.Name} parameter {parameter.Name}");
            }

            foreach (var name in nullable)
            {
                method.GetParameters().Should().Contain(p => p.Name == name, $"{method.DeclaringType.Name}.{method.Name} should have a parameter {name}");
            }
        }

        // The implementer's members must carry the interface's nullability (CS8766/CS8767 otherwise), including the
        // flow attributes of out parameters.
        private static void AssertInterfaceParity(Type implementer, Type @interface)
        {
            var map = implementer.GetInterfaceMap(@interface);
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var interfaceMethod = map.InterfaceMethods[i];
                var targetMethod = map.TargetMethods[i];
                if (!interfaceMethod.ReturnType.IsValueType && interfaceMethod.ReturnType != typeof(void))
                {
                    Return(targetMethod).ReadState.Should().Be(Return(interfaceMethod).ReadState, $"{implementer.Name}.{targetMethod.Name} return vs {@interface.Name}");
                    GenericArgumentStates(Return(targetMethod)).Should().Equal(GenericArgumentStates(Return(interfaceMethod)), $"{implementer.Name}.{targetMethod.Name} return type arguments vs {@interface.Name}");
                }

                var interfaceParameters = interfaceMethod.GetParameters();
                var targetParameters = targetMethod.GetParameters();
                for (var j = 0; j < interfaceParameters.Length; j++)
                {
                    FlowAttributes(targetParameters[j]).Should().Equal(FlowAttributes(interfaceParameters[j]), $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} flow attributes vs {@interface.Name}");

                    var type = interfaceParameters[j].ParameterType;
                    if (type.IsValueType || type.IsGenericParameter)
                    {
                        continue;
                    }

                    s_context.Create(targetParameters[j]).ReadState.Should().Be(s_context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                    GenericArgumentStates(s_context.Create(targetParameters[j])).Should().Equal(GenericArgumentStates(s_context.Create(interfaceParameters[j])), $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} type arguments vs {@interface.Name}");
                }
            }
        }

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

        // ---- Task 1: AutoEncryptionOptions and the Driver encryption types ----

        private static readonly CollectionNamespace s_keyVaultNamespace = CollectionNamespace.FromFullName("keyvault.datakeys");

        private static Dictionary<string, IReadOnlyDictionary<string, object>> CreateKmsProviders() =>
            new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                { "local", new Dictionary<string, object> { { "key", new byte[96] } } }
            };

        // the unset-able reference options (M1: Optional<X?>); tlsOptions defaults to an empty dictionary and the only
        // consumer (LibMongoCryptControllerBase) guards it, so it keeps a non-null type argument (Ruling R1)
        private static readonly string[] s_autoEncryptionOptionalNullable = { "extraOptions", "keyVaultClient", "schemaMap", "encryptedFieldsMap", "kmsConnector" };
        private static readonly string[] s_autoEncryptionOptionalNotNull = { "keyVaultNamespace", "kmsProviders", "tlsOptions", "bypassAutoEncryption" };

        private static void AssertOptionalParameters(MethodBase method, int expectedOptionalCount)
        {
            var optionalParameters = method.GetParameters().Where(p => p.ParameterType.IsGenericType && p.ParameterType.GetGenericTypeDefinition() == typeof(Optional<>)).ToArray();
            optionalParameters.Should().HaveCount(expectedOptionalCount, $"{method.DeclaringType.Name}.{method.Name} Optional<> parameters");
            foreach (var parameter in optionalParameters)
            {
                var typeArgument = s_context.Create(parameter).GenericTypeArguments[0];
                var typeArgumentType = parameter.ParameterType.GetGenericArguments()[0];
                if (typeArgumentType.IsGenericType && typeArgumentType.GetGenericTypeDefinition() == typeof(Nullable<>))
                {
                    typeArgument.ReadState.Should().Be(NullabilityState.Nullable, $"{method.Name} {parameter.Name} is Optional<value type?>");
                    continue;
                }

                var expected = s_autoEncryptionOptionalNullable.Contains(parameter.Name) ? NullabilityState.Nullable : NullabilityState.NotNull;
                typeArgument.ReadState.Should().Be(expected, $"{method.Name} {parameter.Name} Optional<> type argument");
                if (typeArgumentType.IsGenericType)
                {
                    // dictionary keys and values are non-null all the way down
                    GenericArgumentStates(typeArgument).Where(s => s != NullabilityState.NotNull).Should().BeEmpty($"{method.Name} {parameter.Name} nested type arguments");
                }
            }

            foreach (var name in s_autoEncryptionOptionalNullable.Concat(s_autoEncryptionOptionalNotNull))
            {
                method.GetParameters().Should().Contain(p => p.Name == name, $"{method.Name} should have a parameter {name}");
            }
        }

        [Fact]
        public void AutoEncryptionOptions_constructor_and_With_parameters()
        {
            var publicConstructor = typeof(AutoEncryptionOptions).GetConstructors().Single();
            AssertOptionalParameters(publicConstructor, expectedOptionalCount: 8);
            Param(publicConstructor, "keyVaultNamespace").ReadState.Should().Be(NullabilityState.NotNull);
            Param(publicConstructor, "kmsProviders").ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Param(publicConstructor, "kmsProviders")).Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.NotNull);

            var privateConstructor = typeof(AutoEncryptionOptions).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            AssertOptionalParameters(privateConstructor, expectedOptionalCount: 9);
            Param(privateConstructor, "keyVaultNamespace").ReadState.Should().Be(NullabilityState.NotNull);
            Param(privateConstructor, "kmsProviders").ReadState.Should().Be(NullabilityState.NotNull);

            var with = Methods(typeof(AutoEncryptionOptions), nameof(AutoEncryptionOptions.With)).Single();
            AssertOptionalParameters(with, expectedOptionalCount: 10);
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void AutoEncryptionOptions_members()
        {
            var type = typeof(AutoEncryptionOptions);
            var nullableProperties = new[] { "EncryptedFieldsMap", "ExtraOptions", "KmsConnector", "KeyVaultClient", "SchemaMap" };
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => !p.PropertyType.IsValueType).ToArray();
            properties.Select(p => p.Name).Should().BeEquivalentTo("EncryptedFieldsMap", "ExtraOptions", "KmsConnector", "KeyVaultClient", "KeyVaultNamespace", "KmsProviders", "TlsOptions", "SchemaMap");
            foreach (var property in properties)
            {
                var info = s_context.Create(property);
                info.ReadState.Should().Be(nullableProperties.Contains(property.Name) ? NullabilityState.Nullable : NullabilityState.NotNull, property.Name);
                // dictionary keys, values and inner dictionaries are non-null all the way down
                GenericArgumentStates(info).Where(s => s != NullabilityState.NotNull).Should().BeEmpty($"{property.Name} type arguments");
            }

            // the fields behind the properties
            var nullableFields = new[] { "_encryptedFieldsMap", "_extraOptions", "_kmsConnector", "_keyVaultClient", "_schemaMap" };
            foreach (var field in type.GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Where(f => !f.FieldType.IsValueType))
            {
                s_context.Create(field).ReadState.Should().Be(nullableFields.Contains(field.Name) ? NullabilityState.Nullable : NullabilityState.NotNull, field.Name);
            }

            Param(Method(type, nameof(Equals), typeof(object)), 0).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, "ToCryptClientSettings")).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(ToString))).ReadState.Should().Be(NullabilityState.NotNull);
            // the private equality helpers tolerate null operands (ReferenceEquals checks / IsEquivalentTo)
            AssertParameters(Methods(type, "ExtraOptionsEquals").Single(), "x", "y");
            AssertParameters(Methods(type, "ExtraOptionEquals").Single(), "x", "y");
        }

        [Fact]
        public void AutoEncryptionOptions_unset_options_are_null_and_tls_options_default_to_empty()
        {
            var kmsProviders = CreateKmsProviders();
            var subject = new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders);

            subject.KeyVaultClient.Should().BeNull();
            subject.KmsConnector.Should().BeNull();
            subject.ExtraOptions.Should().BeNull();
            subject.SchemaMap.Should().BeNull();
            subject.EncryptedFieldsMap.Should().BeNull();
            subject.TlsOptions.Should().NotBeNull().And.BeEmpty();
            subject.KeyVaultNamespace.Should().BeSameAs(s_keyVaultNamespace);
            subject.KmsProviders.Should().BeSameAs(kmsProviders);

            var cryptClientSettings = subject.ToCryptClientSettings();
            cryptClientSettings.Should().NotBeNull();
            cryptClientSettings.CryptSharedLibPath.Should().BeNull();
            cryptClientSettings.IsCryptSharedLibRequired.Should().NotHaveValue();
            cryptClientSettings.SchemaMap.Should().BeNull();
            cryptClientSettings.EncryptedFieldsMap.Should().BeNull();
            subject.ToString().Should().Be("{ BypassAutoEncryption : False, KmsProviders : { \"local\" : \"<hidden>\" }, KeyVaultNamespace : \"keyvault.datakeys\", TlsOptions : [] }");
            subject.Equals(null).Should().BeFalse();

            // an explicit null is the same as unset for the M1 options
            var explicitNulls = new AutoEncryptionOptions(
                s_keyVaultNamespace,
                kmsProviders,
                extraOptions: Optional.Create<IReadOnlyDictionary<string, object>>(null),
                keyVaultClient: Optional.Create<IMongoClient>(null),
                schemaMap: Optional.Create<IReadOnlyDictionary<string, BsonDocument>>(null),
                encryptedFieldsMap: Optional.Create<IReadOnlyDictionary<string, BsonDocument>>(null),
                kmsConnector: Optional.Create<IKmsConnector>(null));
            explicitNulls.KeyVaultClient.Should().BeNull();
            explicitNulls.KmsConnector.Should().BeNull();
            explicitNulls.ExtraOptions.Should().BeNull();
            explicitNulls.SchemaMap.Should().BeNull();
            explicitNulls.EncryptedFieldsMap.Should().BeNull();
            explicitNulls.Equals(subject).Should().BeTrue();

            // With keeps an unset value and can reset a set one
            var connector = new FakeKmsConnector();
            var withConnector = subject.With(kmsConnector: connector, extraOptions: new Dictionary<string, object> { { "mongocryptdBypassSpawn", true } });
            withConnector.KmsConnector.Should().BeSameAs(connector);
            withConnector.ExtraOptions.Keys.Should().Contain("mongocryptdBypassSpawn");
            subject.With(keyVaultClient: Optional.Create<IMongoClient>(null)).KeyVaultClient.Should().BeNull();
            subject.With().KeyVaultClient.Should().BeNull();
            withConnector.With().KmsConnector.Should().BeSameAs(connector);
            var reset = withConnector.With(kmsConnector: Optional.Create<IKmsConnector>(null), extraOptions: Optional.Create<IReadOnlyDictionary<string, object>>(null));
            reset.KmsConnector.Should().BeNull();
            reset.ExtraOptions.Should().BeNull();
            reset.Equals(subject).Should().BeTrue();
        }

        [Fact]
        public void AutoEncryptionOptions_explicit_null_tls_options_are_stored_unguarded()
        {
            // unguarded by convention (Ruling R1): the constructor stores an explicit null; the only consumer
            // (LibMongoCryptControllerBase, in MongoDB.Driver.Encryption) throws ArgumentNullException("tlsOptions") when the
            // MongoClient creates its auto-encryption controller
            var kmsProviders = CreateKmsProviders();
            var subject = new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders, tlsOptions: Optional.Create<IReadOnlyDictionary<string, SslSettings>>(null));

            subject.TlsOptions.Should().BeNull();
            subject.ToString().Should().Be("{ BypassAutoEncryption : False, KmsProviders : { \"local\" : \"<hidden>\" }, KeyVaultNamespace : \"keyvault.datakeys\" }");
            subject.Equals(new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders)).Should().BeFalse();
            subject.With().TlsOptions.Should().BeNull();
            new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders).With(tlsOptions: Optional.Create<IReadOnlyDictionary<string, SslSettings>>(null)).TlsOptions.Should().BeNull();
        }

        [Fact]
        public void AutoEncryptionOptions_guards()
        {
            var kmsProviders = CreateKmsProviders();

            var exception = Record.Exception(() => new AutoEncryptionOptions(null, kmsProviders));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("keyVaultNamespace");
            exception = Record.Exception(() => new AutoEncryptionOptions(s_keyVaultNamespace, null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProviders");
            exception = Record.Exception(() => new AutoEncryptionOptions(s_keyVaultNamespace, new Dictionary<string, IReadOnlyDictionary<string, object>> { { "local", null } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProvider");
            exception = Record.Exception(() => new AutoEncryptionOptions(s_keyVaultNamespace, new Dictionary<string, IReadOnlyDictionary<string, object>> { { "local", new Dictionary<string, object> { { "key", null } } } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProviderOption");
            exception = Record.Exception(() => new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders, extraOptions: new Dictionary<string, object> { { "mongocryptdURI", null } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("extraOptions");
            exception = Record.Exception(() => new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders, tlsOptions: new Dictionary<string, SslSettings> { { "local", null } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("Value");
            var subject = new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders);
            exception = Record.Exception(() => subject.With(keyVaultNamespace: Optional.Create<CollectionNamespace>(null)));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("keyVaultNamespace");
            exception = Record.Exception(() => subject.With(kmsProviders: Optional.Create<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>>>(null)));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProviders");
        }

        [Fact]
        public void Encryption_helpers_annotations()
        {
            var extraOptionsHelper = typeof(EncryptionExtraOptionsHelper);
            AssertParameters(Methods(extraOptionsHelper, "EnsureThatExtraOptionsAreValid").Single(), "extraOptions");
            var extractPath = Methods(extraOptionsHelper, "ExtractCryptSharedLibPath").Single();
            AssertParameters(extractPath, "dict");
            Return(extractPath).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(extraOptionsHelper, "ExtractCryptSharedLibRequired").Single(), "dict");
            GenericArgumentStates(Param(extractPath, 0)).Where(s => s != NullabilityState.NotNull).Should().BeEmpty();

            var kmsProvidersHelper = typeof(KmsProvidersHelper);
            var ensureKmsProviders = Methods(kmsProvidersHelper, "EnsureKmsProvidersAreValid").Single();
            AssertParameters(ensureKmsProviders);
            GenericArgumentStates(Param(ensureKmsProviders, 0)).Where(s => s != NullabilityState.NotNull).Should().BeEmpty();
            var ensureTls = Methods(kmsProvidersHelper, "EnsureKmsProvidersTlsSettingsAreValid").Single();
            AssertParameters(ensureTls, "kmsProviderTlsSettings");
            GenericArgumentStates(Param(ensureTls, 0)).Where(s => s != NullabilityState.NotNull).Should().BeEmpty();

            var equalityHelper = typeof(KmsProvidersEqualityHelper);
            var equals = Methods(equalityHelper, "Equals").Single(m => m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType != typeof(object));
            AssertParameters(equals, "x", "y");
            GenericArgumentStates(Param(equals, 0)).Where(s => s != NullabilityState.NotNull).Should().BeEmpty();
            AssertParameters(Methods(equalityHelper, "KmsProviderIsEquivalentTo").Single(), "x", "y");
            AssertParameters(Methods(equalityHelper, "KmsProviderOptionEquals").Single(), "x", "y");

            var collectionHelper = typeof(EncryptedCollectionHelper);
            Property(collectionHelper, "AdditionalCreateIndexDocument").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(collectionHelper, "EnsureCollectionsValid").Single(), "schemaMap", "encryptedFieldsMap");
            var getAdditionalCollectionName = Methods(collectionHelper, "GetAdditionalCollectionName").Single();
            AssertParameters(getAdditionalCollectionName);
            Return(getAdditionalCollectionName).ReadState.Should().Be(NullabilityState.NotNull);
            var tryGet = Methods(collectionHelper, "TryGetEffectiveEncryptedFields").Single();
            AssertParameters(tryGet, "encryptedFields", "encryptedFieldsMap", "effectiveEncryptedFields");
            FlowAttributes(tryGet.GetParameters()[3]).Should().Equal("NotNullWhenAttribute(True)");
            var get = Methods(collectionHelper, "GetEffectiveEncryptedFields").Single();
            AssertParameters(get, "encryptedFields", "encryptedFieldsMap");
            Return(get).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Encryption_helpers_behavior()
        {
            EncryptionExtraOptionsHelper.EnsureThatExtraOptionsAreValid(null);
            EncryptionExtraOptionsHelper.ExtractCryptSharedLibPath(null).Should().BeNull();
            EncryptionExtraOptionsHelper.ExtractCryptSharedLibRequired(null).Should().NotHaveValue();
            EncryptionExtraOptionsHelper.ExtractCryptSharedLibPath(new Dictionary<string, object>()).Should().BeNull();
            EncryptionExtraOptionsHelper.ExtractCryptSharedLibPath(new Dictionary<string, object> { { "cryptSharedLibPath", "p" } }).Should().Be("p");
            EncryptionExtraOptionsHelper.ExtractCryptSharedLibRequired(new Dictionary<string, object> { { "cryptSharedLibRequired", true } }).Should().BeTrue();

            KmsProvidersHelper.EnsureKmsProvidersTlsSettingsAreValid(null);
            KmsProvidersEqualityHelper.Equals(null, null).Should().BeTrue();
            KmsProvidersEqualityHelper.Equals(CreateKmsProviders(), null).Should().BeFalse();
            KmsProvidersEqualityHelper.Equals(CreateKmsProviders(), CreateKmsProviders()).Should().BeTrue();

            var collectionNamespace = CollectionNamespace.FromFullName("db.coll");
            EncryptedCollectionHelper.EnsureCollectionsValid(null, null);
            EncryptedCollectionHelper.GetEffectiveEncryptedFields(collectionNamespace, null, null).Should().BeNull();
            EncryptedCollectionHelper.TryGetEffectiveEncryptedFields(collectionNamespace, null, null, out var effectiveEncryptedFields).Should().BeFalse();
            effectiveEncryptedFields.Should().BeNull();
            var map = new Dictionary<string, BsonDocument> { { "db.other", new BsonDocument("x", 1) } };
            EncryptedCollectionHelper.TryGetEffectiveEncryptedFields(collectionNamespace, null, map, out effectiveEncryptedFields).Should().BeFalse();
            effectiveEncryptedFields.Should().BeNull();
            var mapped = new BsonDocument("fields", new BsonArray());
            map.Add("db.coll", mapped);
            EncryptedCollectionHelper.GetEffectiveEncryptedFields(collectionNamespace, null, map).Should().BeSameAs(mapped);
            var explicitFields = new BsonDocument("escCollection", "custom");
            EncryptedCollectionHelper.GetEffectiveEncryptedFields(collectionNamespace, explicitFields, map).Should().BeSameAs(explicitFields);
            EncryptedCollectionHelper.GetAdditionalCollectionName(explicitFields, collectionNamespace, EncryptedCollectionHelper.HelperCollectionForEncryption.Esc).Should().Be("custom");
            EncryptedCollectionHelper.GetAdditionalCollectionName(explicitFields, collectionNamespace, EncryptedCollectionHelper.HelperCollectionForEncryption.Ecos).Should().Be("enxcol_.coll.ecoc");
        }

        [Fact]
        public void KMS_connector_and_provider_interfaces_annotations()
        {
            foreach (var method in typeof(IKmsConnector).GetMethods())
            {
                AssertParameters(method);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
                GenericArgumentStates(Return(method)).Where(s => s != NullabilityState.NotNull).Should().BeEmpty(method.Name);
            }

            var context = typeof(KmsConnectionContext);
            AssertParameters(context.GetConstructors().Single());
            Property(context, nameof(KmsConnectionContext.Host)).ReadState.Should().Be(NullabilityState.NotNull);

            var getCredentials = Method(typeof(IKmsProvider), nameof(IKmsProvider.GetKmsCredentialsAsync), typeof(CancellationToken));
            Return(getCredentials).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(getCredentials)).Should().Equal(NullabilityState.NotNull);
            AssertInterfaceParity(typeof(AzureKmsProvider), typeof(IKmsProvider));
            AssertInterfaceParity(typeof(GcpKmsProvider), typeof(IKmsProvider));
        }

        [Fact]
        public void KMS_connection_context_behavior()
        {
            var exception = Record.Exception(() => new KmsConnectionContext(null, 1));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("host");
            exception = Record.Exception(() => new KmsConnectionContext("", 1));
            exception.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("host");
            var subject = new KmsConnectionContext("kms.example.com", 443);
            subject.Host.Should().Be("kms.example.com");
            subject.Port.Should().Be(443);
        }

        [Fact]
        public void KMS_provider_registry_annotations()
        {
            var register = Method(typeof(IKmsProviderRegistry), nameof(IKmsProviderRegistry.Register), typeof(string), typeof(Func<IKmsProvider>));
            AssertParameters(register);
            GenericArgumentStates(Param(register, 1)).Should().Equal(NullabilityState.NotNull);

            // M2: [NotNullWhen(true)] out IKmsProvider? provider
            var tryCreate = Methods(typeof(IKmsProviderRegistry), nameof(IKmsProviderRegistry.TryCreate)).Single();
            AssertParameters(tryCreate, "provider");
            FlowAttributes(tryCreate.GetParameters()[1]).Should().Equal("NotNullWhenAttribute(True)");

            AssertInterfaceParity(typeof(KmsProviderRegistry), typeof(IKmsProviderRegistry));
            FlowAttributes(Methods(typeof(KmsProviderRegistry), nameof(KmsProviderRegistry.TryCreate)).Single().GetParameters()[1]).Should().Equal("NotNullWhenAttribute(True)");
        }

        [Fact]
        public void KMS_provider_registry_behavior()
        {
            var subject = new KmsProviderRegistry();
            subject.TryCreate("x", out var provider).Should().BeFalse();
            provider.Should().BeNull();
            Record.Exception(() => subject.TryCreate(null, out _)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("providerName");
            Record.Exception(() => subject.Register("x", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("factory");
            Record.Exception(() => subject.Register(null, () => GcpKmsProvider.Instance)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProviderName");

            var defaults = KmsProviderRegistry.CreateDefaultInstance();
            defaults.TryCreate(GcpKmsProvider.ProviderName, out provider).Should().BeTrue();
            provider.Should().BeSameAs(GcpKmsProvider.Instance);
            defaults.TryCreate(AzureKmsProvider.ProviderName, out provider).Should().BeTrue();
            provider.Should().BeSameAs(AzureKmsProvider.Instance);
        }

        [Fact]
        public void Auto_encryption_provider_registry_and_controller_annotations()
        {
            var registry = typeof(IAutoEncryptionProviderRegistry);
            var register = Methods(registry, nameof(IAutoEncryptionProviderRegistry.Register)).Single();
            AssertParameters(register);
            GenericArgumentStates(Param(register, 0)).Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.NotNull);
            var create = Methods(registry, nameof(IAutoEncryptionProviderRegistry.CreateAutoCryptClientController)).Single();
            AssertParameters(create);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            AssertInterfaceParity(typeof(AutoEncryptionProviderRegistry), registry);
            Field(typeof(AutoEncryptionProviderRegistry), "_autoCryptClientControllerFactory").ReadState.Should().Be(NullabilityState.Nullable);

            // the crypt shared library version is null when crypt_shared is not loaded (MongoClient logs "None")
            Return(Method(typeof(IAutoEncryptionLibMongoCryptController), nameof(IAutoEncryptionLibMongoCryptController.CryptSharedLibraryVersion))).ReadState.Should().Be(NullabilityState.Nullable);

            AssertInterfaceParity(typeof(NoopBinaryDocumentFieldCryptor), typeof(IBinaryDocumentFieldDecryptor));
            AssertInterfaceParity(typeof(NoopBinaryDocumentFieldCryptor), typeof(IBinaryCommandFieldEncryptor));

            // consumers annotated in 1j/1l
            Property(typeof(IExtensionManager), nameof(IExtensionManager.KmsProviders)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IExtensionManager), nameof(IExtensionManager.AutoEncryptionProvider)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(MongoClient), "LibMongoCryptController").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(MongoClientSettings), nameof(MongoClientSettings.AutoEncryptionOptions)).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Auto_encryption_provider_registry_behavior()
        {
            var subject = new AutoEncryptionProviderRegistry();
            var kmsProviders = CreateKmsProviders();
            var options = new AutoEncryptionOptions(s_keyVaultNamespace, kmsProviders);

            Record.Exception(() => subject.CreateAutoCryptClientController(null, options)).Should().BeOfType<MongoConfigurationException>();
            // unguarded by convention: a null factory is a no-op while nothing is registered
            subject.Register(null);
            Record.Exception(() => subject.CreateAutoCryptClientController(null, options)).Should().BeOfType<MongoConfigurationException>();

            var controller = new Mock<IAutoEncryptionLibMongoCryptController>().Object;
            Func<IMongoClient, AutoEncryptionOptions, IAutoEncryptionLibMongoCryptController> factory = (c, o) => controller;
            subject.Register(factory);
            subject.Register(factory);
            subject.CreateAutoCryptClientController(null, options).Should().BeSameAs(controller);
            Record.Exception(() => subject.Register((c, o) => controller)).Should().BeOfType<MongoConfigurationException>();
            Record.Exception(() => subject.Register(null)).Should().BeOfType<MongoConfigurationException>();
        }

        // ---- Task 2: Search leaf types (enums, options, results, ranges, query and geo-within definitions) and IMongoSearchIndexManager ----

        // every public type declared in the 19 Task 2 files
        private static readonly Type[] s_searchLeafTypes =
        {
            typeof(GeoShapeRelation), typeof(MatchCriteria), typeof(SearchAutocompleteTokenOrder), typeof(SearchCountType), typeof(HighlightTextType),
            typeof(SearchCountOptions), typeof(SearchFuzzyOptions), typeof(SearchPhraseOptions<>), typeof(SearchTextOptions<>), typeof(SearchTrackingOptions),
            typeof(VectorSearchOperatorOptions<>),
            typeof(SearchHighlight), typeof(SearchHighlightText), typeof(SearchMetaCountResult), typeof(SearchMetaFacetBucketResult), typeof(SearchMetaFacetResult),
            typeof(SearchMetaResult), typeof(SearchScoreDetails), typeof(RankFusionScoreDetails),
            typeof(SearchRange<>), typeof(SearchRangeBuilder), typeof(SearchRangeV2<>), typeof(Bound<>), typeof(SearchRangeV2Builder),
            typeof(SearchQueryDefinition), typeof(SingleSearchQueryDefinition), typeof(MultiSearchQueryDefinition),
            typeof(GeoWithinArea<>), typeof(GeoWithinBox<>), typeof(GeoWithinCircle<>), typeof(GeoWithinGeometry<>),
            typeof(IMongoSearchIndexManager)
        };

        // the only reference-typed positions that are nullable: "Type.Property", "Type.Method(parameter)", "Type.Method()" (return);
        // every other reference-typed position, and every nested element/type argument, is non-null
        private static readonly string[] s_searchLeafNullable =
        {
            "SearchPhraseOptions`1.Score", "SearchPhraseOptions`1.Synonyms",
            "SearchTextOptions`1.Fuzzy", "SearchTextOptions`1.Score", "SearchTextOptions`1.Synonyms",
            "SearchTrackingOptions.SearchTerms", // read state only: [DisallowNull] (guarded setter, rows 38/42)
            "VectorSearchOperatorOptions`1.Filter",
            "SearchHighlight.Texts", "SearchHighlight..ctor(texts)",
            "SearchMetaResult.Count", "SearchMetaResult.Facet", "SearchMetaResult..ctor(count)", "SearchMetaResult..ctor(facet)",
            "SearchScoreDetails.Details", "SearchScoreDetails..ctor(details)",
            "RankFusionScoreDetails.Details", "RankFusionScoreDetails..ctor(details)",
            "SearchRangeV2`1.Min", "SearchRangeV2`1.Max", "SearchRangeV2`1..ctor(min)", "SearchRangeV2`1..ctor(max)",
            "IMongoSearchIndexManager.CreateOne(name)", "IMongoSearchIndexManager.CreateOneAsync(name)",
            "IMongoSearchIndexManager.List(name)", "IMongoSearchIndexManager.List(aggregateOptions)",
            "IMongoSearchIndexManager.ListAsync(name)", "IMongoSearchIndexManager.ListAsync(aggregateOptions)"
        };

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

        // nullable: the allow-list (default: the Task 2 list); nestedNullable: keys whose nested positions are checked by the caller instead
        private static void CheckPosition(NullabilityInfo info, string key, ICollection<string> visited, ICollection<string> failures, bool checkWriteState = false, string[] nullable = null, string[] nestedNullable = null)
        {
            if (info.Type.IsValueType || info.Type.IsGenericParameter)
            {
                return;
            }

            visited.Add(key);
            var expected = (nullable ?? s_searchLeafNullable).Contains(key) ? NullabilityState.Nullable : NullabilityState.NotNull;
            if (info.ReadState != expected)
            {
                failures.Add($"{key} is {info.ReadState}, expected {expected}");
            }

            // [DisallowNull] on SearchTrackingOptions.SearchTerms: the setter is non-null
            var expectedWrite = key == "SearchTrackingOptions.SearchTerms" ? NullabilityState.NotNull : expected;
            if (checkWriteState && info.WriteState != expectedWrite)
            {
                failures.Add($"{key} write state is {info.WriteState}, expected {expectedWrite}");
            }

            if (nestedNullable != null && nestedNullable.Contains(key))
            {
                return;
            }

            foreach (var failure in NestedNotNotNull(info, key))
            {
                failures.Add(failure);
            }
        }

        [Fact]
        public void Search_leaf_types_reflection_sweep()
        {
            var visited = new List<string>();
            var failures = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in s_searchLeafTypes)
            {
                foreach (var property in type.GetProperties(flags))
                {
                    CheckPosition(s_context.Create(property), $"{type.Name}.{property.Name}", visited, failures, checkWriteState: property.SetMethod?.IsPublic == true);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum))
                {
                    CheckPosition(s_context.Create(field), $"{type.Name}.{field.Name}", visited, failures);
                }

                var methods = type.GetMethods(flags).Where(m => !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(s_context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures);
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        CheckPosition(s_context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})", visited, failures);
                    }
                }
            }

            failures.Should().BeEmpty();
            visited.Should().Contain(s_searchLeafNullable, "every allow-listed position exists");
            // the sweep is not vacuous: the non-null positions it pinned include these
            visited.Should().Contain(new[]
            {
                "SearchHighlight.Path", "SearchHighlightText.Value", "SearchMetaFacetResult.Buckets", "SearchMetaFacetBucketResult.Id",
                "SearchScoreDetails.Description", "RankFusionScoreDetails.Description", "SearchQueryDefinition.op_Implicit(query)", "SearchQueryDefinition.op_Implicit(queries)",
                "SearchQueryDefinition.op_Implicit()",
                "SearchQueryDefinition.Render()", "SingleSearchQueryDefinition..ctor(query)", "MultiSearchQueryDefinition..ctor(queries)",
                "GeoWithinBox`1.BottomLeft", "GeoWithinBox`1..ctor(topRight)", "GeoWithinCircle`1.Center", "GeoWithinGeometry`1.Geometry",
                "IMongoSearchIndexManager.DropOne(name)", "IMongoSearchIndexManager.Update(definition)", "IMongoSearchIndexManager.CreateMany(models)",
                "IMongoSearchIndexManager.ListAsync()"
            });
        }

        [Fact]
        public void IMongoSearchIndexManager_matches_the_nested_implementation_and_keeps_its_parameter_names()
        {
            var @interface = typeof(IMongoSearchIndexManager);
            var implementation = typeof(MongoCollectionImpl<BsonDocument>.MongoSearchIndexManager);
            AssertInterfaceParity(implementation, @interface);

            // annotation only: the interface keeps its parameter names and defaults
            @interface.GetMethods().Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.Name + (p.HasDefaultValue ? (p.ParameterType.IsValueType ? " = default" : " = " + (p.DefaultValue ?? "null")) : "")))})")
                .Should().BeEquivalentTo(
                    "CreateMany(models, cancellationToken = default)",
                    "CreateManyAsync(models, cancellationToken = default)",
                    "CreateOne(definition, name = null, cancellationToken = default)",
                    "CreateOne(model, cancellationToken = default)",
                    "CreateOneAsync(definition, name = null, cancellationToken = default)",
                    "CreateOneAsync(model, cancellationToken = default)",
                    "DropOne(name, cancellationToken = default)",
                    "DropOneAsync(name, cancellationToken = default)",
                    "List(name = null, aggregateOptions = null, cancellationToken = default)",
                    "ListAsync(name = null, aggregateOptions = null, cancellationToken = default)",
                    "Update(name, definition, cancellationToken = default)",
                    "UpdateAsync(name, definition, cancellationToken = default)");

            // the implementation's own parameter names (not copied into the interface)
            var map = implementation.GetInterfaceMap(@interface);
            var renamed = new List<string>();
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var interfaceParameters = map.InterfaceMethods[i].GetParameters();
                var targetParameters = map.TargetMethods[i].GetParameters();
                for (var j = 0; j < interfaceParameters.Length; j++)
                {
                    if (interfaceParameters[j].Name != targetParameters[j].Name)
                    {
                        renamed.Add($"{map.InterfaceMethods[i].Name}: {interfaceParameters[j].Name} -> {targetParameters[j].Name}");
                    }
                }
            }

            renamed.Should().BeEquivalentTo(
                "DropOne: name -> indexName", "DropOneAsync: name -> indexName", "List: name -> indexName", "ListAsync: name -> indexName",
                "Update: name -> indexName", "UpdateAsync: name -> indexName");
        }

        [Fact]
        public void Search_score_details_mirror_ScoreFusionScoreDetails()
        {
            // row 93: Description non-null (required by the class-map creator), Details nullable ([BsonDefaultValue(null)]) with non-null elements
            var reference = typeof(ScoreFusionScoreDetails);
            var referenceConstructor = reference.GetConstructors().Single();
            foreach (var type in new[] { typeof(RankFusionScoreDetails), typeof(SearchScoreDetails) })
            {
                var constructor = type.GetConstructors().Single();
                foreach (var name in new[] { "Description", "Details" })
                {
                    Property(type, name).ReadState.Should().Be(Property(reference, name).ReadState, $"{type.Name}.{name}");
                    var parameterName = char.ToLowerInvariant(name[0]) + name.Substring(1);
                    Param(constructor, parameterName).WriteState.Should().Be(Param(referenceConstructor, parameterName).WriteState, $"{type.Name} constructor {parameterName}");
                }

                Property(type, "Description").ReadState.Should().Be(NullabilityState.NotNull);
                Property(type, "Details").ReadState.Should().Be(NullabilityState.Nullable);
                Property(type, "Details").ElementType.ReadState.Should().Be(NullabilityState.NotNull);
                type.GetProperty("Details").GetCustomAttributes(typeof(MongoDB.Bson.Serialization.Attributes.BsonDefaultValueAttribute), false).Should().ContainSingle();
            }
        }

        [Fact]
        public void VectorSearchOperatorOptions_mirrors_VectorSearchOptions()
        {
            var operatorOptions = typeof(VectorSearchOperatorOptions<BsonDocument>);
            var stageOptions = typeof(VectorSearchOptions<BsonDocument>);
            var shared = operatorOptions.GetProperties().Select(p => p.Name).Intersect(stageOptions.GetProperties().Select(p => p.Name)).ToArray();
            shared.Should().BeEquivalentTo("Filter", "NumberOfCandidates", "Exact");
            foreach (var name in shared)
            {
                Property(operatorOptions, name).ReadState.Should().Be(Property(stageOptions, name).ReadState, name);
                Property(operatorOptions, name).WriteState.Should().Be(Property(stageOptions, name).WriteState, name);
            }

            Property(operatorOptions, "Filter").ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void SearchTrackingOptions_SearchTerms_is_DisallowNull_nullable()
        {
            var property = typeof(SearchTrackingOptions).GetProperty(nameof(SearchTrackingOptions.SearchTerms));
            // the compiler emits a property's [DisallowNull] on the setter's value parameter
            FlowAttributes(property.SetMethod.GetParameters().Single()).Should().Equal("DisallowNullAttribute()");
            var info = s_context.Create(property);
            info.ReadState.Should().Be(NullabilityState.Nullable);
            info.WriteState.Should().Be(NullabilityState.NotNull);
            Field(typeof(SearchTrackingOptions), "_searchTerms").ReadState.Should().Be(NullabilityState.Nullable);

            // the internal option renderers and the query fields
            foreach (var type in new[] { typeof(SearchTrackingOptions), typeof(SearchCountOptions), typeof(SearchFuzzyOptions) })
            {
                Return(Method(type, "Render")).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            Field(typeof(SingleSearchQueryDefinition), "_query").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(MultiSearchQueryDefinition), "_queries").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(MultiSearchQueryDefinition), "_queries").ElementType.ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Search_options_and_ranges_behavior()
        {
            // null until set; the setter guards; Render omits an unset value
            var tracking = new SearchTrackingOptions();
            tracking.SearchTerms.Should().BeNull();
            tracking.Render().Should().Be(new BsonDocument());
            Record.Exception(() => tracking.SearchTerms = null).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => tracking.SearchTerms = "").Should().BeOfType<ArgumentException>();
            tracking.SearchTerms = "t";
            tracking.Render().Should().Be(new BsonDocument("searchTerms", "t"));

            new SearchCountOptions().Threshold.Should().NotHaveValue();
            new SearchCountOptions().Render().Should().Be(new BsonDocument());
            new SearchFuzzyOptions().Render().Should().Be(new BsonDocument());
            new VectorSearchOperatorOptions<BsonDocument>().Filter.Should().BeNull();
            var text = new SearchTextOptions<BsonDocument>();
            (text.Fuzzy, text.Score, text.Synonyms).Should().Be((null, null, null));
            var phrase = new SearchPhraseOptions<BsonDocument>();
            (phrase.Score, phrase.Synonyms).Should().Be((null, null));

            // SearchRangeV2: the builders set one bound and copy the other (null when unset)
            var gt = SearchRangeV2Builder.Gt(5);
            gt.Min.Value.Should().Be(5);
            gt.Min.Inclusive.Should().BeFalse();
            gt.Max.Should().BeNull();
            var lte = SearchRangeV2Builder.Lte(7);
            lte.Min.Should().BeNull();
            lte.Max.Inclusive.Should().BeTrue();
            var both = SearchRangeV2Builder.Gte(1).Lt(3);
            (both.Min.Value, both.Min.Inclusive, both.Max.Value, both.Max.Inclusive).Should().Be((1, true, 3, false));
            var empty = new SearchRangeV2<int>(null, null);
            (empty.Min, empty.Max).Should().Be((null, null));
            new Bound<string>(null).Value.Should().BeNull(); // caller-chosen TValue: unguarded

            // SearchRange: Nullable<TValue> bounds
            SearchRangeBuilder.Gt(5).Max.Should().NotHaveValue();
            SearchRangeBuilder.Lt(5).Min.Should().NotHaveValue();
        }

        private static TResult DeserializeWithUnregisteredClassMap<TResult>(string json)
        {
            // a class map serializer that is not registered (freezing may register the object class map in the default registry: harmless and repeatable)
            var classMap = new BsonClassMap<TResult>(cm => cm.AutoMap());
            classMap.Freeze();
            var serializer = new BsonClassMapSerializer<TResult>(classMap);
            using var reader = new BsonDocumentReader(BsonDocument.Parse(json));
            return serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
        }

        [Fact]
        public void Search_results_behavior()
        {
            var meta = DeserializeWithUnregisteredClassMap<SearchMetaResult>("{ }");
            meta.Count.Should().BeNull();
            meta.Facet.Should().BeNull();

            var rankFusion = DeserializeWithUnregisteredClassMap<RankFusionScoreDetails>("{ value : 1, description : 'd' }");
            rankFusion.Description.Should().Be("d");
            rankFusion.Details.Should().BeNull();
            var searchScore = DeserializeWithUnregisteredClassMap<SearchScoreDetails>("{ value : 1, description : 'd' }");
            searchScore.Description.Should().Be("d");
            searchScore.Details.Should().BeNull();

            // row 93: a missing required description throws; an explicit BSON null is stored as null (unverified whether Atlas sends either)
            Record.Exception(() => DeserializeWithUnregisteredClassMap<RankFusionScoreDetails>("{ value : 1 }")).Should().BeOfType<BsonSerializationException>();
            Record.Exception(() => DeserializeWithUnregisteredClassMap<SearchScoreDetails>("{ value : 1 }")).Should().BeOfType<BsonSerializationException>();
            DeserializeWithUnregisteredClassMap<RankFusionScoreDetails>("{ value : 1, description : null }").Description.Should().BeNull();
            DeserializeWithUnregisteredClassMap<SearchScoreDetails>("{ value : 1, description : null }").Description.Should().BeNull();

            var highlight = DeserializeWithUnregisteredClassMap<SearchHighlight>("{ path : 'p', score : 1 }");
            highlight.Path.Should().Be("p");
            highlight.Texts.Should().BeNull();

            // a BSON null bucket id arrives as BsonNull.Value (non-null BsonValue)
            DeserializeWithUnregisteredClassMap<SearchMetaFacetBucketResult>("{ _id : null, count : 2 }").Id.Should().BeSameAs(BsonNull.Value);
        }

        [Fact]
        public void Search_query_and_geo_within_behavior()
        {
            // the implicit conversions are not null-in/null-out: a null source throws from the guarded constructors
            Record.Exception(() => { SearchQueryDefinition q = (string)null; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("query");
            Record.Exception(() => { SearchQueryDefinition q = (string[])null; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("queries");
            Record.Exception(() => { SearchQueryDefinition q = (List<string>)null; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("queries");
            SearchQueryDefinition single = "x";
            single.Render().Should().Be(new BsonString("x"));
            SearchQueryDefinition multiple = new List<string> { "a", "b" };
            multiple.Render().Should().Be(new BsonArray { "a", "b" });
            // elements are unguarded (non-null by convention): a null element renders as BSON null
            new MultiSearchQueryDefinition(new[] { "a", null }).Render().Should().Be(new BsonArray { "a", BsonNull.Value });

            var point = GeoJson.Point(GeoJson.Geographic(1, 2));
            Record.Exception(() => new GeoWithinBox<GeoJson2DGeographicCoordinates>(null, point)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("bottomLeft");
            Record.Exception(() => new GeoWithinBox<GeoJson2DGeographicCoordinates>(point, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("topRight");
            Record.Exception(() => new GeoWithinCircle<GeoJson2DGeographicCoordinates>(null, 1)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("center");
            Record.Exception(() => new GeoWithinGeometry<GeoJson2DGeographicCoordinates>(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("geometry");
            Record.Exception(() => new SingleSearchQueryDefinition(null)).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => new MultiSearchQueryDefinition(null)).Should().BeOfType<ArgumentNullException>();
        }

        // ---- Task 3: Search definitions, paths, scores, spans, facets and search options ----

        // every public type declared in the 13 Task 3 files
        private static readonly Type[] s_searchDefinitionTypes =
        {
            typeof(SearchDefinition<>), typeof(SearchDefinitionExtensions), typeof(BsonDocumentSearchDefinition<>), typeof(JsonSearchDefinition<>),
            typeof(SearchPathDefinition<>), typeof(SearchPathDefinitionBuilder<>),
            typeof(SearchScoreDefinition<>), typeof(SearchScoreDefinitionBuilder<>), typeof(SearchScoreFunction<>), typeof(SearchScoreFunctionBuilder<>),
            typeof(SearchSpanDefinition<>), typeof(SearchSpanDefinitionBuilder<>), typeof(SearchFacet<>), typeof(SearchFacetBuilder<>),
            typeof(SearchHighlightOptions<>), typeof(SearchOptions<>)
        };

        // the only reference-typed public/protected positions that are nullable (keys as in the Task 2 sweep)
        private static readonly string[] s_searchDefinitionNullable =
        {
            // U3: null-in/null-out conversions ([return: NotNullIfNotNull])
            "SearchDefinition`1.op_Implicit(document)", "SearchDefinition`1.op_Implicit(json)", "SearchDefinition`1.op_Implicit()",
            // optional facet defaults (rendered only when non-null)
            "SearchFacetBuilder`1.Date(default)", "SearchFacetBuilder`1.Number(default)",
            // plain settable options (1j options shape)
            "SearchOptions`1.CountOptions", "SearchOptions`1.Highlight", "SearchOptions`1.IndexName", "SearchOptions`1.Sort", "SearchOptions`1.Tracking",
            "SearchOptions`1.SearchAfter", "SearchOptions`1.SearchBefore"
        };

        // U1: the one selector whose nested result type argument is nullable (checked separately)
        private static readonly string[] s_searchDefinitionNestedNullable = { "SearchHighlightOptions`1..ctor(path)" };

        private static bool IsPublicOrProtected(MethodBase method) => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

        [Fact]
        public void Search_definition_types_reflection_sweep()
        {
            var visited = new List<string>();
            var failures = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in s_searchDefinitionTypes)
            {
                foreach (var property in type.GetProperties(flags).Where(p => p.GetMethod != null && IsPublicOrProtected(p.GetMethod)))
                {
                    CheckPosition(s_context.Create(property), $"{type.Name}.{property.Name}", visited, failures, checkWriteState: property.SetMethod?.IsPublic == true, nullable: s_searchDefinitionNullable);
                }

                foreach (var field in type.GetFields(flags).Where(f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly))
                {
                    CheckPosition(s_context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable: s_searchDefinitionNullable);
                }

                var methods = type.GetMethods(flags).Where(m => IsPublicOrProtected(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(IsPublicOrProtected)))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(s_context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures, nullable: s_searchDefinitionNullable);
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        CheckPosition(s_context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})", visited, failures, nullable: s_searchDefinitionNullable, nestedNullable: s_searchDefinitionNestedNullable);
                    }
                }
            }

            failures.Should().BeEmpty();
            visited.Should().Contain(s_searchDefinitionNullable, "every allow-listed position exists");
            visited.Should().Contain(s_searchDefinitionNestedNullable);
            // the sweep is not vacuous: the non-null positions it pinned include these
            visited.Should().Contain(new[]
            {
                "SearchDefinition`1.Render()", "SearchPathDefinition`1.Render()", "SearchScoreDefinition`1.Render()", "SearchScoreFunction`1.Render()",
                "SearchSpanDefinition`1.Render()", "SearchFacet`1.Render()", "SearchHighlightOptions`1.Render()", "BsonDocumentSearchDefinition`1.Render()",
                "SearchPathDefinition`1.op_Implicit(field)", "SearchPathDefinition`1.op_Implicit(fieldName)", "SearchPathDefinition`1.op_Implicit(fields)",
                "SearchPathDefinition`1.op_Implicit(fieldNames)", "SearchPathDefinition`1.op_Implicit()", "SearchPathDefinition`1.RenderField(fieldDefinition)",
                "SearchPathDefinition`1.RenderField()", "SearchDefinitionExtensions.UseConfiguredSerializers(searchDefinition)",
                "SearchFacet`1.Name", "SearchFacet`1..ctor(name)", "SearchFacetBuilder`1.Date(name)", "SearchFacetBuilder`1.Number(boundaries)",
                "SearchHighlightOptions`1.Path", "SearchPathDefinitionBuilder`1.Multi(fields)", "SearchScoreFunctionBuilder`1.Add(operands)",
                "SearchSpanDefinitionBuilder`1.Term(query)", "BsonDocumentSearchDefinition`1.Document", "JsonSearchDefinition`1.Json"
            });

            // every Render of the public types returns non-null (the abstract/virtual ones are what user subclasses override)
            foreach (var type in s_searchDefinitionTypes)
            {
                foreach (var render in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name == "Render"))
                {
                    Return(render).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.Render");
                }
            }

            typeof(SearchSpanDefinition<>).GetMethod("Render").IsVirtual.Should().BeTrue();
            typeof(SearchSpanDefinition<>).GetMethod("Render").IsAbstract.Should().BeFalse();
        }

        [Fact]
        public void Search_definition_flow_attributes_and_U1_selector()
        {
            // U3: the two SearchDefinition<T> conversions are null-in/null-out
            var conversions = Methods(typeof(SearchDefinition<>), "op_Implicit");
            conversions.Should().HaveCount(2);
            foreach (var conversion in conversions)
            {
                var parameter = conversion.GetParameters().Single();
                conversion.ReturnParameter.CustomAttributes
                    .Where(a => a.AttributeType.Name == "NotNullIfNotNullAttribute")
                    .Select(a => (string)a.ConstructorArguments.Single().Value)
                    .Should().Equal(parameter.Name);
                Param(conversion, 0).ReadState.Should().Be(NullabilityState.Nullable);
                Return(conversion).ReadState.Should().Be(NullabilityState.Nullable);
            }

            // the other conversions and every other public/protected member of the 13 files carry no flow attribute
            var flowAttributed = new List<string>();
            foreach (var type in s_searchDefinitionTypes)
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(IsPublicOrProtected))
                {
                    if (method.ReturnParameter.CustomAttributes.Any(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis") || method.GetParameters().Any(p => FlowAttributes(p).Length != 0))
                    {
                        flowAttributed.Add($"{type.Name}.{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.Name))})");
                    }
                }
            }

            foreach (var type in s_searchDefinitionTypes)
            {
                foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(IsPublicOrProtected))
                {
                    if (constructor.GetParameters().Any(p => FlowAttributes(p).Length != 0))
                    {
                        flowAttributed.Add($"{type.Name}..ctor({string.Join(", ", constructor.GetParameters().Select(p => p.Name))})");
                    }
                }
            }

            flowAttributed.Should().BeEquivalentTo("SearchDefinition`1.op_Implicit(document)", "SearchDefinition`1.op_Implicit(json)");

            // U1: exactly one Expression<Func<TDocument, object>> selector in the 13 files, and its result is object?
            var objectSelectors = new List<string>();
            foreach (var type in s_searchDefinitionTypes)
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors()))
                {
                    foreach (var parameter in method.GetParameters())
                    {
                        var parameterType = parameter.ParameterType.IsArray ? parameter.ParameterType.GetElementType() : parameter.ParameterType;
                        if (parameterType.IsGenericType && parameterType.GetGenericTypeDefinition() == typeof(System.Linq.Expressions.Expression<>)
                            && parameterType.GetGenericArguments()[0].GetGenericArguments().Last() == typeof(object))
                        {
                            var info = s_context.Create(parameter);
                            var funcInfo = (parameter.ParameterType.IsArray ? info.ElementType : info).GenericTypeArguments.Single();
                            objectSelectors.Add($"{type.Name}.{method.Name}({parameter.Name}) => {funcInfo.GenericTypeArguments.Last().ReadState}");
                        }
                    }
                }
            }

            objectSelectors.Should().Equal("SearchHighlightOptions`1..ctor(path) => Nullable");
        }

        [Fact]
        public void Search_definition_internal_members()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

            // RenderedFieldDefinition.FieldSerializer is nullable (1k row 96): the internal out parameters carry it
            var renderAndGet = typeof(SearchPathDefinition<BsonDocument>).GetMethod("RenderAndGetFieldSerializer", flags);
            Param(renderAndGet, "fieldSerializer").ReadState.Should().Be(NullabilityState.Nullable);
            Return(renderAndGet).ReadState.Should().Be(NullabilityState.NotNull);
            var single = typeof(SearchPathDefinition<BsonDocument>).Assembly.GetType("MongoDB.Driver.Search.SingleSearchPathDefinition`1").MakeGenericType(typeof(BsonDocument));
            var overrideMethod = single.GetMethod("RenderAndGetFieldSerializer", flags);
            overrideMethod.GetBaseDefinition().DeclaringType.Should().Be(typeof(SearchPathDefinition<BsonDocument>));
            Param(overrideMethod, "fieldSerializer").ReadState.Should().Be(NullabilityState.Nullable);
            var renderField = typeof(SearchPathDefinition<BsonDocument>).GetMethods(flags).Single(m => m.Name == "RenderField" && m.GetParameters().Length == 3);
            Param(renderField, "fieldSerializer").ReadState.Should().Be(NullabilityState.Nullable);
            Param(renderField, "fieldDefinition").ReadState.Should().Be(NullabilityState.NotNull);
            Return(renderField).ReadState.Should().Be(NullabilityState.NotNull);

            // OperatorSearchDefinition<T>: path optional (score-only operators), score optional, RenderArguments takes a nullable serializer
            var operatorDefinition = typeof(SearchDefinition<BsonDocument>).Assembly.GetType("MongoDB.Driver.Search.OperatorSearchDefinition`1").MakeGenericType(typeof(BsonDocument));
            Field(operatorDefinition, "_path").ReadState.Should().Be(NullabilityState.Nullable);
            Field(operatorDefinition, "_score").ReadState.Should().Be(NullabilityState.Nullable);
            var renderArguments = operatorDefinition.GetMethod("RenderArguments", flags);
            Param(renderArguments, "fieldSerializer").ReadState.Should().Be(NullabilityState.Nullable);
            Return(renderArguments).ReadState.Should().Be(NullabilityState.NotNull);
            var constructors = operatorDefinition.GetConstructors(flags);
            constructors.Should().HaveCount(3);
            foreach (var constructor in constructors)
            {
                AssertParameters(constructor, constructor.GetParameters().Any(p => p.Name == "score") ? new[] { "score" } : Array.Empty<string>());
            }

            // the internal facets: the optional default is nullable, path/boundaries non-null
            foreach (var name in new[] { "DateSearchFacet`1", "NumberSearchFacet`1" })
            {
                var facet = typeof(SearchFacet<BsonDocument>).Assembly.GetType("MongoDB.Driver.Search." + name).MakeGenericType(typeof(BsonDocument));
                Field(facet, "_default").ReadState.Should().Be(NullabilityState.Nullable, name);
                Field(facet, "_path").ReadState.Should().Be(NullabilityState.NotNull, name);
                AssertParameters(facet.GetConstructors().Single(), "default");
            }

            Field(typeof(SearchHighlightOptions<BsonDocument>), "_path").ReadState.Should().Be(NullabilityState.NotNull);
            Return(typeof(SearchSpanDefinition<BsonDocument>).GetMethod("RenderClause", flags)).ReadState.Should().Be(NullabilityState.NotNull);

            // SearchOptions<T>: the seven reference-typed options are nullable, the two flags are bool
            var options = typeof(SearchOptions<BsonDocument>);
            options.GetProperties().Select(p => p.Name).Should().BeEquivalentTo(
                "CountOptions", "Highlight", "IndexName", "ReturnStoredSource", "ScoreDetails", "Sort", "Tracking", "SearchAfter", "SearchBefore");
            foreach (var name in new[] { "CountOptions", "Highlight", "IndexName", "Sort", "Tracking", "SearchAfter", "SearchBefore" })
            {
                Property(options, name).ReadState.Should().Be(NullabilityState.Nullable, name);
                Property(options, name).WriteState.Should().Be(NullabilityState.Nullable, name);
            }

            options.GetProperty("ReturnStoredSource").PropertyType.Should().Be(typeof(bool));
            options.GetProperty("ScoreDetails").PropertyType.Should().Be(typeof(bool));

            // the 1k Builders<T> properties return the annotated builders (non-null)
            foreach (var name in new[] { "Search", "SearchPath", "SearchScore", "SearchScoreFunction", "SearchFacet", "SearchSpan" })
            {
                Property(typeof(Builders<BsonDocument>), name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
        }

        private sealed class SearchDoc
        {
            public string Name { get; set; }
            public double Rank { get; set; }
        }

        private static RenderArgs<SearchDoc> CreateSearchDocRenderArgs()
        {
            // an unregistered class-map serializer (see DeserializeWithUnregisteredClassMap)
            var classMap = new BsonClassMap<SearchDoc>(cm => cm.AutoMap());
            classMap.Freeze();
            return new RenderArgs<SearchDoc>(new BsonClassMapSerializer<SearchDoc>(classMap), BsonSerializer.SerializerRegistry);
        }

        private static RenderArgs<BsonDocument> BsonDocumentRenderArgs => new(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry);

        [Fact]
        public void Search_definition_conversions_behavior()
        {
            // U3: SearchDefinition<T> conversions are null-in/null-out
            SearchDefinition<SearchDoc> fromJson = (string)null;
            fromJson.Should().BeNull();
            SearchDefinition<SearchDoc> fromDocument = (BsonDocument)null;
            fromDocument.Should().BeNull();
            SearchDefinition<SearchDoc> json = "{ text : { query : 'a', path : 'b' } }";
            json.Should().BeOfType<JsonSearchDefinition<SearchDoc>>();
            Record.Exception(() => { SearchDefinition<SearchDoc> empty = ""; }).Should().BeOfType<ArgumentException>();

            // SearchPathDefinition<T> conversions construct guarded definitions: null throws (non-null in and out)
            Record.Exception(() => { SearchPathDefinition<BsonDocument> p = (string)null; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("fieldName");
            Record.Exception(() => { SearchPathDefinition<BsonDocument> p = (FieldDefinition<BsonDocument>)null; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("field");
            Record.Exception(() => { SearchPathDefinition<BsonDocument> p = (FieldDefinition<BsonDocument>[])null; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("fields");
            Record.Exception(() => { SearchPathDefinition<BsonDocument> p = (List<FieldDefinition<BsonDocument>>)null; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("fields");
            Record.Exception(() => { SearchPathDefinition<BsonDocument> p = (string[])null; }).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => { SearchPathDefinition<BsonDocument> p = (List<string>)null; }).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => { SearchPathDefinition<BsonDocument> p = new[] { "a", null }; }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("fieldName");
            SearchPathDefinition<BsonDocument> path = "a";
            path.Render(BsonDocumentRenderArgs).Should().Be(new BsonString("a"));

            // the receiver of UseConfiguredSerializers is dereferenced on the throw path
            Record.Exception(() => SearchDefinitionExtensions.UseConfiguredSerializers<BsonDocument>(null, true)).Should().BeOfType<NullReferenceException>();
            Record.Exception(() => ((SearchDefinition<BsonDocument>)"{ }").UseConfiguredSerializers(true)).Should().BeOfType<NotSupportedException>();
        }

        [Fact]
        public void Search_definition_render_behavior()
        {
            var args = BsonDocumentRenderArgs;

            // OperatorSearchDefinition: score rendered only when set; a score-only operator has no path
            Builders<BsonDocument>.Search.Exists("x").Render(args).Should().Be(BsonDocument.Parse("{ exists : { path : 'x' } }"));
            Builders<BsonDocument>.Search.Text("p", "q")
                .Render(args)["text"].AsBsonDocument.Names.Should().NotContain("score");
            Builders<BsonDocument>.Search.Text("p", "q", score: Builders<BsonDocument>.SearchScore.Constant(2))
                .Render(args)["text"]["score"].Should().Be(BsonDocument.Parse("{ constant : { value : 2.0 } }"));
            Builders<BsonDocument>.Search.QueryString("p", "a").Render(args)["queryString"].AsBsonDocument.Names.Should().NotContain("path");

            // RenderAndGetFieldSerializer: the base (non-single paths) and a string field of a BsonDocument have no field serializer
            Builders<BsonDocument>.SearchPath.Wildcard("a*").RenderAndGetFieldSerializer(args, out var wildcardSerializer).Should().Be(new BsonDocument("wildcard", "a*"));
            wildcardSerializer.Should().BeNull();
            Builders<BsonDocument>.SearchPath.Single("a").RenderAndGetFieldSerializer(args, out var stringFieldSerializer).Should().Be(new BsonString("a"));
            stringFieldSerializer.Should().BeNull();

            // facets: an unset default is omitted; the facet name is unguarded but required (row 80): a null name fails when rendered
            Builders<BsonDocument>.SearchFacet.Number("n", "age", new BsonValue[] { 0, 10 }, @default: null).Render(args)
                .Should().Be(BsonDocument.Parse("{ type : 'number', path : 'age', boundaries : [0, 10] }"));
            Builders<BsonDocument>.SearchFacet.Date("d", "ts", new[] { DateTime.UnixEpoch }, @default: "other").Render(args)["default"].Should().Be(new BsonString("other"));
            var unnamed = Builders<BsonDocument>.SearchFacet.String(null, "p");
            unnamed.Name.Should().BeNull();
            Record.Exception(() => Builders<BsonDocument>.Search.Facet(Builders<BsonDocument>.Search.Exists("x"), unnamed).Render(args))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("name");

            // spans, scores and functions render non-null documents
            Builders<BsonDocument>.SearchSpan.First(Builders<BsonDocument>.SearchSpan.Term("p", "q"), 3).Render(args)
                .Should().Be(BsonDocument.Parse("{ first : { operator : { term : { query : 'q', path : 'p' } }, endPositionLte : 3 } }"));
            Builders<BsonDocument>.SearchScore.Boost("rank", 1).Render(args).Should().Be(BsonDocument.Parse("{ boost : { path : 'rank', undefined : 1.0 } }"));
            Builders<BsonDocument>.SearchScoreFunction.Relevance().Render(args).Should().Be(BsonDocument.Parse("{ score : 'relevance' }"));

            // the U1 selector constructor renders the member path
            new SearchHighlightOptions<SearchDoc>(x => x.Name).Render(CreateSearchDocRenderArgs()).Should().Be(BsonDocument.Parse("{ path : 'Name' }"));
            Record.Exception(() => new SearchHighlightOptions<BsonDocument>((SearchPathDefinition<BsonDocument>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("path");
            Record.Exception(() => new SearchHighlightOptions<BsonDocument>("p").Path = null).Should().BeOfType<ArgumentNullException>();
        }

        [Fact]
        public void Search_stage_renders_only_the_set_search_options()
        {
            var registry = BsonSerializer.SerializerRegistry;
            var definition = Builders<BsonDocument>.Search.Exists("x");

            // unset (null) options are omitted (each factory runs only when its option is non-null)
            var options = new SearchOptions<BsonDocument> { Highlight = null, CountOptions = new SearchCountOptions(), Sort = null, Tracking = null };
            options.IndexName.Should().BeNull();
            options.SearchAfter.Should().BeNull();
            options.SearchBefore.Should().BeNull();
            var stage = PipelineStageDefinitionBuilder.Search<BsonDocument, BsonDocument>(definition, null, options);
            var rendered = stage.Render(new(BsonDocumentSerializer.Instance, registry)).Document["$search"].AsBsonDocument;
            rendered.Names.Should().Equal("exists", "count");

            // set options are rendered
            options = new SearchOptions<BsonDocument>
            {
                Highlight = new SearchHighlightOptions<BsonDocument>("h"),
                CountOptions = new SearchCountOptions(),
                Sort = Builders<BsonDocument>.Sort.Ascending("s"),
                IndexName = "i",
                Tracking = new SearchTrackingOptions { SearchTerms = "t" },
                SearchAfter = "after",
                SearchBefore = "before"
            };
            stage = PipelineStageDefinitionBuilder.Search<BsonDocument, BsonDocument>(definition, null, options);
            rendered = stage.Render(new(BsonDocumentSerializer.Instance, registry)).Document["$search"].AsBsonDocument;
            rendered.Should().Be(BsonDocument.Parse(
                "{ exists : { path : 'x' }, highlight : { path : 'h' }, count : { }, sort : { s : 1 }, index : 'i', tracking : { searchTerms : 't' }, searchAfter : 'after', searchBefore : 'before' }"));

            // a null SearchOptions is replaced by an empty one
            PipelineStageDefinitionBuilder.Search<BsonDocument, BsonDocument>(definition, null, null).Render(new(BsonDocumentSerializer.Instance, registry))
                .Document.Should().Be(BsonDocument.Parse("{ $search : { exists : { path : 'x' } } }"));
        }

        // ---- Task 4: Search operator builder ----

        // every public type declared in the 3 Task 4 files
        private static readonly Type[] s_searchOperatorTypes =
        {
            typeof(SearchDefinitionBuilder<>), typeof(CompoundSearchDefinitionBuilder<>),
            typeof(EqualsSearchOperatorOptions<>), typeof(InSearchOperatorOptions<>), typeof(RangeSearchOperatorOptions<>)
        };

        // the only reference-typed public positions that are nullable (keys as in the Task 2 sweep; a key covers every overload
        // with that parameter name): the optional score modifiers and options, and the null-tolerant non-defaulted Phrase/Text
        // options and Text synonyms (P3, row 130); the option structs' members (default(struct) leaves them null)
        private static readonly string[] s_searchOperatorNullable =
        {
            "SearchDefinitionBuilder`1.Autocomplete(score)", "SearchDefinitionBuilder`1.Compound(score)", "SearchDefinitionBuilder`1.EmbeddedDocument(score)",
            "SearchDefinitionBuilder`1.Equals(score)", "SearchDefinitionBuilder`1.GeoShape(score)", "SearchDefinitionBuilder`1.GeoWithin(score)",
            "SearchDefinitionBuilder`1.HasAncestor(score)", "SearchDefinitionBuilder`1.HasRoot(score)", "SearchDefinitionBuilder`1.In(score)",
            "SearchDefinitionBuilder`1.Near(score)", "SearchDefinitionBuilder`1.Phrase(score)", "SearchDefinitionBuilder`1.QueryString(score)",
            "SearchDefinitionBuilder`1.Range(score)", "SearchDefinitionBuilder`1.Regex(score)", "SearchDefinitionBuilder`1.Text(score)",
            "SearchDefinitionBuilder`1.Wildcard(score)", "SearchDefinitionBuilder`1.VectorSearch(score)",
            "SearchDefinitionBuilder`1.Autocomplete(fuzzy)", "SearchDefinitionBuilder`1.Text(fuzzy)",
            "SearchDefinitionBuilder`1.Phrase(options)", "SearchDefinitionBuilder`1.Text(options)", "SearchDefinitionBuilder`1.VectorSearch(options)",
            "SearchDefinitionBuilder`1.Text(synonyms)",
            "CompoundSearchDefinitionBuilder`1..ctor(score)",
            "EqualsSearchOperatorOptions`1.DoesNotAffect", "EqualsSearchOperatorOptions`1.Score",
            "InSearchOperatorOptions`1.DoesNotAffect", "InSearchOperatorOptions`1.Score",
            "RangeSearchOperatorOptions`1.DoesNotAffect", "RangeSearchOperatorOptions`1.Score"
        };

        private static bool IsSelector(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Linq.Expressions.Expression<>);

        [Fact]
        public void Search_operator_builder_reflection_sweep()
        {
            var visited = new List<string>();
            var failures = new List<string>();
            var nullableParameters = 0;
            var nullableProperties = 0;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in s_searchOperatorTypes)
            {
                foreach (var property in type.GetProperties(flags))
                {
                    var info = s_context.Create(property);
                    CheckPosition(info, $"{type.Name}.{property.Name}", visited, failures, checkWriteState: true, nullable: s_searchOperatorNullable);
                    nullableProperties += info.ReadState == NullabilityState.Nullable ? 1 : 0;
                }

                var methods = type.GetMethods(flags).Where(m => !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(s_context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures, nullable: s_searchOperatorNullable);
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        var key = $"{type.Name}.{method.Name}({parameter.Name})";
                        var info = s_context.Create(parameter);
                        if (IsSelector(parameter.ParameterType))
                        {
                            // the expression and its Func are non-null; the selector result is checked by Search_operator_builder_selectors
                            visited.Add(key);
                            info.ReadState.Should().Be(NullabilityState.NotNull, key);
                            info.GenericTypeArguments.Single().ReadState.Should().Be(NullabilityState.NotNull, key);
                            continue;
                        }

                        CheckPosition(info, key, visited, failures, nullable: s_searchOperatorNullable);
                        var isReference = !info.Type.IsValueType && !info.Type.IsGenericParameter;
                        nullableParameters += isReference && info.ReadState == NullabilityState.Nullable ? 1 : 0;
                    }
                }
            }

            failures.Should().BeEmpty();
            visited.Should().Contain(s_searchOperatorNullable, "every allow-listed position exists");
            // 50 score (incl. Compound) + 4 fuzzy + 2 VectorSearch options + 2 Phrase options + 2 Text options + 2 Text synonyms
            // in SearchDefinitionBuilder, and the CompoundSearchDefinitionBuilder constructor's score
            nullableParameters.Should().Be(63);
            nullableProperties.Should().Be(6);
            // the sweep is not vacuous: the non-null positions it pinned include these
            visited.Should().Contain(new[]
            {
                "SearchDefinitionBuilder`1.Autocomplete(query)", "SearchDefinitionBuilder`1.Autocomplete()", "SearchDefinitionBuilder`1.Compound()",
                "SearchDefinitionBuilder`1.EmbeddedDocument(operator)", "SearchDefinitionBuilder`1.Facet(operator)", "SearchDefinitionBuilder`1.Facet(facets)",
                "SearchDefinitionBuilder`1.GeoShape(geometry)", "SearchDefinitionBuilder`1.GeoWithin(area)", "SearchDefinitionBuilder`1.GeoWithin(geometry)",
                "SearchDefinitionBuilder`1.In(values)", "SearchDefinitionBuilder`1.MoreLikeThis(like)", "SearchDefinitionBuilder`1.Near(origin)",
                "SearchDefinitionBuilder`1.QueryString(defaultPath)", "SearchDefinitionBuilder`1.QueryString(query)", "SearchDefinitionBuilder`1.Span(clause)",
                "SearchDefinitionBuilder`1.VectorSearch(queryVector)", "SearchDefinitionBuilder`1.Equals(path)", "SearchDefinitionBuilder`1.Range(path)",
                "CompoundSearchDefinitionBuilder`1.Must(clauses)", "CompoundSearchDefinitionBuilder`1.Filter()", "CompoundSearchDefinitionBuilder`1.DoesNotAffect(facetName)",
                "CompoundSearchDefinitionBuilder`1.ToSearchDefinition()", "CompoundSearchDefinitionBuilder`1.op_Implicit(builder)", "CompoundSearchDefinitionBuilder`1.op_Implicit()"
            });

            // annotation only: the 58 '= null' defaults of SearchDefinitionBuilder (and the compound constructor's) are unchanged
            typeof(SearchDefinitionBuilder<>).GetMethods(flags).SelectMany(m => m.GetParameters()).Count(p => p.HasDefaultValue && p.DefaultValue == null).Should().Be(58);
            typeof(SearchDefinitionBuilder<>).GetMethods(flags).Should().HaveCount(75);
        }

        [Fact]
        public void Search_operator_builder_selectors()
        {
            // the 27 Expression<Func<TDocument, TField>> selectors are bare (TField carries the caller's nullability); the 10
            // Expression<Func<TDocument, IEnumerable<TField>>> selectors have a nullable result (U2); no object selectors
            var bare = new List<string>();
            var enumerable = new List<string>();
            var other = new List<string>();
            foreach (var type in new[] { typeof(SearchDefinitionBuilder<>), typeof(CompoundSearchDefinitionBuilder<>) })
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors()))
                {
                    foreach (var parameter in method.GetParameters().Where(p => IsSelector(p.ParameterType)))
                    {
                        var resultType = parameter.ParameterType.GetGenericArguments()[0].GetGenericArguments().Last();
                        var result = s_context.Create(parameter).GenericTypeArguments.Single().GenericTypeArguments.Last();
                        var entry = $"{type.Name}.{method.Name}({parameter.Name}) => {resultType.Name}";
                        if (resultType.IsGenericParameter)
                        {
                            bare.Add(entry);
                        }
                        else if (resultType.IsGenericType && resultType.GetGenericTypeDefinition() == typeof(IEnumerable<>) && resultType.GetGenericArguments()[0].IsGenericParameter)
                        {
                            enumerable.Add($"{entry} {result.ReadState}");
                        }
                        else
                        {
                            other.Add($"{entry} {result.ReadState}");
                        }
                    }
                }
            }

            bare.Should().HaveCount(27);
            other.Should().BeEmpty("there are no object (U1) or other fixed-type selectors");
            enumerable.Should().HaveCount(10);
            enumerable.Should().OnlyContain(e => e.EndsWith("IEnumerable`1 Nullable"));
            enumerable.Select(e => e.Split('(')[0]).Should().BeEquivalentTo(
                "SearchDefinitionBuilder`1.EmbeddedDocument", "SearchDefinitionBuilder`1.Equals", "SearchDefinitionBuilder`1.Equals", "SearchDefinitionBuilder`1.HasAncestor",
                "SearchDefinitionBuilder`1.In", "SearchDefinitionBuilder`1.In",
                "SearchDefinitionBuilder`1.Range", "SearchDefinitionBuilder`1.Range", "SearchDefinitionBuilder`1.Range", "SearchDefinitionBuilder`1.Range");

            // the FieldDefinition twins keep non-null type arguments (row 115/167: the typed sites forward with path!)
            foreach (var name in new[] { "EmbeddedDocument", "HasAncestor" })
            {
                var twin = typeof(SearchDefinitionBuilder<>).GetMethods().Single(m => m.Name == name && !IsSelector(m.GetParameters()[0].ParameterType));
                Param(twin, "path").GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.NotNull, name);
            }
        }

        [Fact]
        public void Search_operator_definitions_internal_members()
        {
            var assembly = typeof(SearchDefinition<>).Assembly;
            var operatorBase = assembly.GetType("MongoDB.Driver.Search.OperatorSearchDefinition`1");
            var operatorTypes = assembly.GetTypes()
                .Where(t => t.BaseType is { IsGenericType: true } b && b.GetGenericTypeDefinition() == operatorBase)
                .ToArray();
            operatorTypes.Should().HaveCount(21);

            var nullableFields = new[]
            {
                "AutocompleteSearchDefinition`1._fuzzy",
                "CompoundSearchDefinition`1._must", "CompoundSearchDefinition`1._mustNot", "CompoundSearchDefinition`1._should", "CompoundSearchDefinition`1._filter",
                "CompoundSearchDefinition`1._doesNotAffect", "EqualsSearchDefinition`2._doesNotAffect", "InSearchDefinition`2._doesNotAffect", "RangeSearchDefinition`2._doesNotAffect",
                "FacetSearchDefinition`1._operator", "PhraseSearchDefinition`1._synonyms",
                "TextSearchDefinition`1._fuzzy", "TextSearchDefinition`1._matchCriteria", "TextSearchDefinition`1._synonyms",
                "VectorSearchDefinition`1._options"
            };
            var nullableConstructorParameters = new[]
            {
                "AutocompleteSearchDefinition`1..ctor(fuzzy)",
                "CompoundSearchDefinition`1..ctor(must)", "CompoundSearchDefinition`1..ctor(mustNot)", "CompoundSearchDefinition`1..ctor(should)",
                "CompoundSearchDefinition`1..ctor(filter)", "CompoundSearchDefinition`1..ctor(doesNotAffect)",
                "FacetSearchDefinition`1..ctor(operator)", "PhraseSearchDefinition`1..ctor(options)", "TextSearchDefinition`1..ctor(options)",
                "VectorSearchDefinition`1..ctor(options)"
            };

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            var visited = new List<string>();
            var failures = new List<string>();
            var renderArgumentsOverrides = 0;
            foreach (var type in operatorTypes)
            {
                var renderArguments = type.GetMethod("RenderArguments", flags);
                if (renderArguments != null)
                {
                    renderArgumentsOverrides++;
                    renderArguments.GetBaseDefinition().DeclaringType.GetGenericTypeDefinition().Should().Be(operatorBase);
                    Param(renderArguments, "fieldSerializer").ReadState.Should().Be(NullabilityState.Nullable, $"{type.Name}.RenderArguments");
                    Return(renderArguments).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.RenderArguments");
                }

                foreach (var field in type.GetFields(flags))
                {
                    CheckPosition(s_context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable: nullableFields);
                }

                foreach (var constructor in type.GetConstructors(flags))
                {
                    foreach (var parameter in constructor.GetParameters())
                    {
                        var key = $"{type.Name}..ctor({parameter.Name})";
                        CheckPosition(s_context.Create(parameter), key, visited, failures,
                            nullable: parameter.Name == "score" ? new[] { key } : nullableConstructorParameters);
                    }
                }
            }

            renderArgumentsOverrides.Should().Be(20, "every operator except exists renders arguments");
            failures.Should().BeEmpty();
            visited.Should().Contain(nullableFields).And.Contain(nullableConstructorParameters);
            visited.Should().Contain(new[]
            {
                "EmbeddedDocumentSearchDefinition`2._operator", "FacetSearchDefinition`1._facets", "GeoShapeSearchDefinition`2._geometry", "GeoWithinSearchDefinition`2._area",
                "HasAncestorSearchDefinition`1._ancestorPath", "MoreLikeThisSearchDefinition`2._like", "NearSearchDefinition`1._origin", "QueryStringSearchDefinition`1._defaultPath",
                "SpanSearchDefinition`1._clause", "VectorSearchDefinition`1._queryVector", "TextSearchDefinition`1._query", "InSearchDefinition`2._values",
                "EmbeddedDocumentSearchDefinition`2..ctor(path)", "FacetSearchDefinition`1..ctor(facets)", "NearSearchDefinition`1..ctor(origin)"
            });

            // CompoundSearchDefinitionBuilder: the clause lists are null until a clause is added
            var builder = typeof(CompoundSearchDefinitionBuilder<>);
            foreach (var name in new[] { "_must", "_mustNot", "_should", "_filter", "_doesNotAffect", "_score" })
            {
                Field(builder, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
        }

        private sealed class OperatorItem
        {
            public string A { get; set; }
        }

        private sealed class OperatorDoc
        {
            public string Name { get; set; }
            public List<string> Tags { get; set; }
            public string[] Labels { get; set; }
            public List<OperatorItem> Items { get; set; }
            public double[] Emb { get; set; }
            public int Age { get; set; }
        }

        // unregistered class-map serializers and a private registry (EmbeddedDocument looks up the item serializer in
        // args.SerializerRegistry), so that no class map is registered globally
        private static RenderArgs<OperatorDoc> CreateOperatorDocRenderArgs()
        {
            var itemClassMap = new BsonClassMap<OperatorItem>(cm => cm.AutoMap());
            itemClassMap.Freeze();
            var itemSerializer = new BsonClassMapSerializer<OperatorItem>(itemClassMap);
            var documentClassMap = new BsonClassMap<OperatorDoc>(cm =>
            {
                cm.AutoMap();
                cm.GetMemberMap(x => x.Items).SetSerializer(new EnumerableInterfaceImplementerSerializer<List<OperatorItem>, OperatorItem>(itemSerializer));
            });
            documentClassMap.Freeze();
            var registry = new BsonSerializerRegistry();
            registry.RegisterSerializer(typeof(OperatorItem), itemSerializer);
            return new RenderArgs<OperatorDoc>(new BsonClassMapSerializer<OperatorDoc>(documentClassMap), registry);
        }

        [Fact]
        public void Search_operator_builder_render_behavior()
        {
            var args = CreateOperatorDocRenderArgs();
            var search = Builders<OperatorDoc>.Search;

            // optional score/options/fuzzy are omitted when null
            search.Text(x => x.Name, "a", score: null).Render(args).Should().Be(BsonDocument.Parse("{ text : { query : 'a', path : 'Name' } }"));
            search.Autocomplete(x => x.Name, "a", fuzzy: null).Render(args).Should().Be(BsonDocument.Parse("{ autocomplete : { query : 'a', path : 'Name' } }"));
            search.Autocomplete(x => x.Name, "a", fuzzy: new SearchFuzzyOptions { MaxEdits = 1 }).Render(args)["autocomplete"]["fuzzy"]
                .Should().Be(BsonDocument.Parse("{ maxEdits : 1 }"));
            search.Text(x => x.Name, "a", fuzzy: new SearchFuzzyOptions { MaxEdits = 1 }).Render(args)["text"]["fuzzy"].Should().Be(BsonDocument.Parse("{ maxEdits : 1 }"));

            // P3: the non-defaulted Text/Phrase options and Text synonyms tolerate null (rendered as not set)
            search.Text(x => x.Name, "a", (SearchTextOptions<OperatorDoc>)null).Render(args).Should().Be(BsonDocument.Parse("{ text : { query : 'a', path : 'Name' } }"));
            search.Text("Name", "a", (string)null).Render(args).Should().Be(BsonDocument.Parse("{ text : { query : 'a', path : 'Name' } }"));
            search.Text("Name", "a", "syn").Render(args).Should().Be(BsonDocument.Parse("{ text : { query : 'a', synonyms : 'syn', path : 'Name' } }"));
            search.Phrase(x => x.Name, "a", (SearchPhraseOptions<OperatorDoc>)null).Render(args).Should().Be(BsonDocument.Parse("{ phrase : { query : 'a', path : 'Name' } }"));

            // U2 selectors render the member path
            search.Equals(x => x.Tags, "t").Render(args).Should().Be(BsonDocument.Parse("{ equals : { value : 't', path : 'Tags' } }"));
            search.In(x => x.Labels, new[] { "a", "b" }).Render(args).Should().Be(BsonDocument.Parse("{ in : { value : ['a', 'b'], path : 'Labels' } }"));
            search.EmbeddedDocument(x => x.Items, Builders<OperatorItem>.Search.Exists(i => i.A)).Render(args)
                .Should().Be(BsonDocument.Parse("{ embeddedDocument : { operator : { exists : { path : 'Items.A' } }, path : 'Items' } }"));
            search.HasAncestor(x => x.Items, search.Exists(x => x.Name)).Render(args)
                .Should().Be(BsonDocument.Parse("{ hasAncestor : { ancestorPath : 'Items', operator : { exists : { path : 'Name' } } } }"));

            // option structs: default(struct) leaves DoesNotAffect and Score null (omitted)
            search.Equals(x => x.Name, "n", default(EqualsSearchOperatorOptions<OperatorDoc>)).Render(args).Should().Be(BsonDocument.Parse("{ equals : { value : 'n', path : 'Name' } }"));
            search.Equals(x => x.Name, "n", new EqualsSearchOperatorOptions<OperatorDoc> { DoesNotAffect = new[] { "f" }, Score = Builders<OperatorDoc>.SearchScore.Constant(1) }).Render(args)
                .Should().Be(BsonDocument.Parse("{ equals : { value : 'n', doesNotAffect : ['f'], path : 'Name', score : { constant : { value : 1.0 } } } }"));
            search.In(x => x.Name, new[] { "a" }, new InSearchOperatorOptions<OperatorDoc> { DoesNotAffect = new[] { "f" } }).Render(args)["in"]["doesNotAffect"].Should().Be(new BsonArray { "f" });
            search.Range(x => x.Age, SearchRangeBuilder.Gt(1)).Render(args).Should().Be(BsonDocument.Parse("{ range : { gt : 1, path : 'Age' } }"));
            search.Range(x => x.Age, SearchRangeBuilder.Gt(1), new RangeSearchOperatorOptions<OperatorDoc> { DoesNotAffect = new[] { "f" } }).Render(args)["range"]["doesNotAffect"]
                .Should().Be(new BsonArray { "f" });
            Record.Exception(() => search.Equals(x => x.Name, "n", new EqualsSearchOperatorOptions<OperatorDoc> { DoesNotAffect = new[] { (string)null } }))
                .Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("DoesNotAffect");

            // compound: clauses that were never added are omitted, a null score is not rendered
            search.Compound().Must(search.Exists(x => x.Name)).ToSearchDefinition().Render(args)
                .Should().Be(BsonDocument.Parse("{ compound : { must : [{ exists : { path : 'Name' } }] } }"));
            search.Compound(score: null).ToSearchDefinition().Render(args).Should().Be(BsonDocument.Parse("{ compound : { } }"));
            SearchDefinition<OperatorDoc> compound = search.Compound().MustNot(search.Exists(x => x.Name)).Should(search.Text(x => x.Name, "a")).Filter(search.Exists(x => x.Age))
                .MinimumShouldMatch(1).DoesNotAffect("f");
            compound.Render(args).Should().Be(BsonDocument.Parse(
                "{ compound : { mustNot : [{ exists : { path : 'Name' } }], should : [{ text : { query : 'a', path : 'Name' } }], filter : [{ exists : { path : 'Age' } }], minimumShouldMatch : 1, doesNotAffect : ['f'] } }"));

            // facet: the facets-only overload has no operator
            search.Facet(Builders<OperatorDoc>.SearchFacet.String("s", x => x.Name)).Render(args)
                .Should().Be(BsonDocument.Parse("{ facet : { facets : { s : { type : 'string', path : 'Name' } } } }"));
            search.Facet(search.Exists(x => x.Name), Builders<OperatorDoc>.SearchFacet.String("s", x => x.Name)).Render(args)["facet"]["operator"]
                .Should().Be(BsonDocument.Parse("{ exists : { path : 'Name' } }"));

            // vector search: no options means no filter
            search.VectorSearch(x => x.Emb, new[] { 1.0, 2.0 }, 10, null).Render(args)
                .Should().Be(BsonDocument.Parse("{ vectorSearch : { queryVector : [1.0, 2.0], limit : 10, numCandidates : 100, path : 'Emb' } }"));
            search.VectorSearch(x => x.Emb, new[] { 1.0, 2.0 }, 10, new VectorSearchOperatorOptions<OperatorDoc>()).Render(args)["vectorSearch"].AsBsonDocument.Names.Should().NotContain("filter");
            search.VectorSearch(x => x.Emb, new[] { 1.0, 2.0 }, 10, new VectorSearchOperatorOptions<OperatorDoc> { Filter = new BsonDocument("Age", 1) }).Render(args)["vectorSearch"]["filter"]
                .Should().Be(new BsonDocument("Age", 1));
        }

        [Fact]
        public void Search_operator_builder_guards()
        {
            var search = Builders<BsonDocument>.Search;
            var exists = search.Exists("x");

            Record.Exception(() => search.Compound().Must((IEnumerable<SearchDefinition<BsonDocument>>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("newClauses");
            Record.Exception(() => search.Compound().Should((SearchDefinition<BsonDocument>[])null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("newClauses");
            Record.Exception(() => search.Compound().DoesNotAffect(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("facetName");
            Record.Exception(() => search.Facet((SearchDefinition<BsonDocument>)null, Builders<BsonDocument>.SearchFacet.String("s", "p"))).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("operator");
            Record.Exception(() => search.Facet(exists, (IEnumerable<SearchFacet<BsonDocument>>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("facets");
            Record.Exception(() => search.EmbeddedDocument<BsonDocument>("p", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("operator");
            Record.Exception(() => search.HasAncestor<BsonDocument>("p", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("operator");
            Record.Exception(() => search.HasRoot(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("operator");
            Record.Exception(() => search.GeoShape("p", GeoShapeRelation.Within, (GeoJsonGeometry<GeoJson2DGeographicCoordinates>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("geometry");
            Record.Exception(() => search.GeoWithin("p", (GeoWithinArea<GeoJson2DGeographicCoordinates>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("area");
            Record.Exception(() => search.GeoWithin("p", (GeoJsonGeometry<GeoJson2DGeographicCoordinates>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("geometry");
            Record.Exception(() => search.In("p", (IEnumerable<string>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("values");
            Record.Exception(() => search.MoreLikeThis((IEnumerable<BsonDocument>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("like");
            Record.Exception(() => search.QueryString("p", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("query");
            Record.Exception(() => search.QueryString(null, "q")).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("field");
            Record.Exception(() => search.Text("p", (SearchQueryDefinition)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("query");
            Record.Exception(() => search.Span(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("clause");
            Record.Exception(() => search.VectorSearch("p", null, 1)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("queryVector");
            Record.Exception(() => search.Exists((FieldDefinition<BsonDocument>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("field");

            // Near's GeoJSON origin is unguarded but required (row 80): a null origin fails when rendered
            var near = search.Near("p", (GeoJsonPoint<GeoJson2DGeographicCoordinates>)null, 1.0);
            Record.Exception(() => near.Render(BsonDocumentRenderArgs)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            // a null like element (bare TLike) serializes to null and fails in BsonArray.Add when rendered (the hybrid ! in MoreLikeThis)
            var likeNull = search.MoreLikeThis(new BsonDocument[] { null });
            Record.Exception(() => likeNull.Render(BsonDocumentRenderArgs)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            search.MoreLikeThis(new BsonDocument("a", 1)).Render(BsonDocumentRenderArgs).Should().Be(BsonDocument.Parse("{ moreLikeThis : { like : [{ a : 1 }] } }"));
            // a null clause element is stored and fails when rendered (elements are non-null by convention, row 108)
            var nullClause = search.Compound().Must(new SearchDefinition<BsonDocument>[] { null }).ToSearchDefinition();
            Record.Exception(() => nullClause.Render(BsonDocumentRenderArgs)).Should().BeOfType<NullReferenceException>();
            // a null compound builder: the conversion dereferences it
            Record.Exception(() => { SearchDefinition<BsonDocument> d = (CompoundSearchDefinitionBuilder<BsonDocument>)null; }).Should().BeOfType<NullReferenceException>();
        }

        // ---- Task 5: GridFS options, exceptions, file info and serializers ----

        // every public type declared in the 15 Task 5 files (GridFSIdFilter is internal: pinned separately)
        private static readonly Type[] s_gridFsLeafTypes =
        {
            typeof(GridFSBucketOptions), typeof(ImmutableGridFSBucketOptions), typeof(GridFSDownloadOptions), typeof(GridFSDownloadByNameOptions),
            typeof(GridFSUploadOptions), typeof(GridFSFindOptions<>), typeof(GridFSFindOptions),
            typeof(GridFSException), typeof(GridFSChunkException), typeof(GridFSFileNotFoundException),
            typeof(GridFSFileInfo<>), typeof(GridFSFileInfo),
            typeof(IGridFSFileInfoSerializer<>), typeof(GridFSFileInfoSerializer<>), typeof(GridFSFileInfoSerializer)
        };

        // the only reference-typed public/protected positions that are nullable (keys as in the Task 2 sweep; a key covers every
        // overload with that parameter name): the bucket-option concerns (null means "inherit the database setting"), the
        // optional upload metadata and the absent file metadata, the optional find sorts, and the 1e exception shapes
        private static readonly string[] s_gridFsLeafNullable =
        {
            "GridFSBucketOptions.ReadConcern", "GridFSBucketOptions.ReadPreference", "GridFSBucketOptions.WriteConcern",
            "ImmutableGridFSBucketOptions.ReadConcern", "ImmutableGridFSBucketOptions.ReadPreference", "ImmutableGridFSBucketOptions.WriteConcern",
            "GridFSUploadOptions.Metadata", "GridFSFileInfo`1.Metadata", "GridFSFileInfo.Metadata",
            "GridFSFindOptions`1.Sort", "GridFSFindOptions.Sort",
            "GridFSException..ctor(message)", "GridFSException..ctor(innerException)"
        };

        private static bool IsPublicOrProtectedMember(MethodBase method) => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

        [Fact]
        public void GridFS_leaf_types_reflection_sweep()
        {
            var visited = new List<string>();
            var failures = new List<string>();
            var nullableParameters = 0;
            var nullableProperties = 0;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in s_gridFsLeafTypes)
            {
                foreach (var property in type.GetProperties(flags).Where(p => (p.GetMethod ?? p.SetMethod) is var accessor && IsPublicOrProtectedMember(accessor)))
                {
                    var info = s_context.Create(property);
                    CheckPosition(info, $"{type.Name}.{property.Name}", visited, failures, checkWriteState: property.SetMethod?.IsPublic == true, nullable: s_gridFsLeafNullable);
                    nullableProperties += !info.Type.IsValueType && !info.Type.IsGenericParameter && info.ReadState == NullabilityState.Nullable ? 1 : 0;
                }

                var methods = type.GetMethods(flags).Where(m => IsPublicOrProtectedMember(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(IsPublicOrProtectedMember)))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(s_context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures, nullable: s_gridFsLeafNullable);
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        var info = s_context.Create(parameter);
                        CheckPosition(info, $"{type.Name}.{method.Name}({parameter.Name})", visited, failures, nullable: s_gridFsLeafNullable);
                        var isReference = !info.Type.IsValueType && !info.Type.IsGenericParameter;
                        nullableParameters += isReference && info.ReadState == NullabilityState.Nullable ? 1 : 0;
                    }
                }
            }

            failures.Should().BeEmpty();
            visited.Should().Contain(s_gridFsLeafNullable, "every allow-listed position exists");
            nullableProperties.Should().Be(11);
            nullableParameters.Should().Be(3); // GridFSException message x2 and innerException
            // the sweep is not vacuous: the non-null positions it pinned include these
            visited.Should().Contain(new[]
            {
                "GridFSBucketOptions.BucketName", "ImmutableGridFSBucketOptions.BucketName", "ImmutableGridFSBucketOptions.SerializerRegistry",
                "ImmutableGridFSBucketOptions.Defaults", "GridFSBucketOptions..ctor(other)", "ImmutableGridFSBucketOptions..ctor(other)",
                "GridFSChunkException..ctor(id)", "GridFSChunkException..ctor(reason)", "GridFSFileNotFoundException..ctor(id)", "GridFSFileNotFoundException..ctor(filename)",
                "GridFSFileInfo`1.Filename", "GridFSFileInfo`1.BackingDocument", "GridFSFileInfo`1..ctor(backingDocument)", "GridFSFileInfo`1..ctor(fileInfoSerializer)",
                "GridFSFileInfo.Filename", "GridFSFileInfo.BackingDocument", "GridFSFileInfo..ctor(backingDocument)",
                "GridFSFileInfoSerializer`1..ctor(idSerializer)", "GridFSFileInfoSerializer`1.CreateInstance()", "GridFSFileInfoSerializer`1.CreateInstance(backingDocument)",
                "GridFSFileInfoSerializer.Instance", "GridFSFileInfoSerializer.CreateInstance()", "GridFSFileInfoSerializer.CreateInstance(backingDocument)"
            });

            // the concerns are plain nullable (no [DisallowNull]: no guarding setter); BucketName's guarded setter is non-null
            foreach (var name in new[] { "ReadConcern", "ReadPreference", "WriteConcern" })
            {
                Property(typeof(GridFSBucketOptions), name).WriteState.Should().Be(NullabilityState.Nullable, name);
                typeof(GridFSBucketOptions).GetProperty(name).CustomAttributes.Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis").Should().BeEmpty(name);
            }

            Property(typeof(GridFSBucketOptions), "BucketName").WriteState.Should().Be(NullabilityState.NotNull);
        }

        // The nullable flags stored on the InterfaceImpl metadata row of `type` for its implementation of the generic interface
        // `interfaceDefinition` (System.Reflection does not expose them; position 0 is the interface itself, position 1 its first
        // type argument, ...), falling back to the type's NullableContextAttribute (0 = oblivious) when the row has no NullableAttribute.
        private static byte InterfaceImplNullableFlag(Type type, Type interfaceDefinition, int position)
        {
            using var peReader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(type.Assembly.Location));
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
            var definition = reader.GetTypeDefinition(System.Reflection.Metadata.Ecma335.MetadataTokens.TypeDefinitionHandle(type.MetadataToken));
            string Name(System.Reflection.Metadata.EntityHandle handle) => handle.Kind == System.Reflection.Metadata.HandleKind.TypeDefinition
                ? reader.GetString(reader.GetTypeDefinition((System.Reflection.Metadata.TypeDefinitionHandle)handle).Name)
                : reader.GetString(reader.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)handle).Name);
            foreach (var implementation in definition.GetInterfaceImplementations().Select(reader.GetInterfaceImplementation))
            {
                if (implementation.Interface.Kind != System.Reflection.Metadata.HandleKind.TypeSpecification)
                {
                    continue;
                }

                var signature = reader.GetBlobReader(reader.GetTypeSpecification((System.Reflection.Metadata.TypeSpecificationHandle)implementation.Interface).Signature);
                signature.ReadSignatureTypeCode().Should().Be(System.Reflection.Metadata.SignatureTypeCode.GenericTypeInstance);
                signature.ReadSignatureTypeCode();
                if (Name(signature.ReadTypeHandle()) != interfaceDefinition.Name)
                {
                    continue;
                }

                foreach (var attribute in implementation.GetCustomAttributes().Select(reader.GetCustomAttribute))
                {
                    var constructor = attribute.Constructor;
                    var attributeType = constructor.Kind == System.Reflection.Metadata.HandleKind.MethodDefinition
                        ? reader.GetTypeDefinition(reader.GetMethodDefinition((System.Reflection.Metadata.MethodDefinitionHandle)constructor).GetDeclaringType()).Name
                        : reader.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)reader.GetMemberReference((System.Reflection.Metadata.MemberReferenceHandle)constructor).Parent).Name;
                    if (reader.GetString(attributeType) != "NullableAttribute")
                    {
                        continue;
                    }

                    var blob = reader.GetBlobReader(attribute.Value);
                    blob.ReadUInt16(); // prolog
                    if (blob.Length == 5)
                    {
                        return blob.ReadByte(); // NullableAttribute(byte): one flag for every position
                    }

                    var count = blob.ReadInt32(); // NullableAttribute(byte[])
                    var flags = Enumerable.Range(0, count).Select(_ => blob.ReadByte()).ToArray();
                    return flags[position];
                }

                return NullableFlag(Array.Empty<CustomAttributeData>(), type, position);
            }

            throw new InvalidOperationException($"{type.Name} does not implement {interfaceDefinition.Name}");
        }

        [Fact]
        public void GridFS_file_info_serializers_declare_a_nullable_file_info_type_argument()
        {
            // M3 (row 3 / 1e ChangeStreamDocumentSerializer precedent): BsonDocumentBackedClassSerializer maps BSON null to a null
            // file info, so the serializers, and therefore the public interface, carry GridFSFileInfo<TFileId>? (position 1)
            NullableFlag(typeof(GridFSFileInfoSerializer<>).CustomAttributes, typeof(GridFSFileInfoSerializer<>), 1).Should().Be(2, "BsonDocumentBackedClassSerializer<GridFSFileInfo<TFileId>?>");
            NullableFlag(typeof(GridFSFileInfoSerializer).CustomAttributes, typeof(GridFSFileInfoSerializer), 1).Should().Be(2, "BsonDocumentBackedClassSerializer<GridFSFileInfo?>");
            typeof(GridFSFileInfoSerializer<>).BaseType.GetGenericTypeDefinition().Should().Be(typeof(BsonDocumentBackedClassSerializer<>));
            typeof(GridFSFileInfoSerializer).BaseType.Should().Be(typeof(BsonDocumentBackedClassSerializer<GridFSFileInfo>));

            InterfaceImplNullableFlag(typeof(IGridFSFileInfoSerializer<>), typeof(IBsonSerializer<>), 1).Should().Be(2, "IGridFSFileInfoSerializer<TFileId> : IBsonSerializer<GridFSFileInfo<TFileId>?>");
            // parity: the single implementer agrees with the interface (CS8766 otherwise) and with its base type
            InterfaceImplNullableFlag(typeof(GridFSFileInfoSerializer<>), typeof(IBsonSerializer<>), 1).Should().Be(2, "GridFSFileInfoSerializer<TFileId> implements IBsonSerializer<GridFSFileInfo<TFileId>?>");
            // (the compat GridFSFileInfoSerializer declares no interface of its own: IBsonSerializer<GridFSFileInfo?> comes from its base type)
            typeof(GridFSFileInfoSerializer).GetInterfaces().Should().Contain(typeof(IBsonSerializer<GridFSFileInfo>));
            typeof(IGridFSFileInfoSerializer<>).GetInterfaces().Select(i => i.Name).Should().BeEquivalentTo("IBsonSerializer`1", "IBsonSerializer", "IBsonDocumentSerializer");
            typeof(IGridFSFileInfoSerializer<>).GetMembers().Should().BeEmpty();
            typeof(GridFSFileInfoSerializer<ObjectId>).GetInterfaces().Should().Contain(typeof(IGridFSFileInfoSerializer<ObjectId>));
        }

        [Fact]
        public void GridFS_leaf_types_internal_members()
        {
            foreach (var type in new[] { typeof(GridFSBucketOptions), typeof(ImmutableGridFSBucketOptions) })
            {
                Field(type, "_bucketName").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                foreach (var name in new[] { "_readConcern", "_readPreference", "_writeConcern" })
                {
                    Field(type, name).ReadState.Should().Be(NullabilityState.Nullable, $"{type.Name}.{name}");
                }
            }

            Field(typeof(GridFSUploadOptions), "_metadata").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(GridFSFindOptions<>), "_sort").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(GridFSFindOptions), "_sort").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(GridFSFileInfoSerializer), "s_instance").ReadState.Should().Be(NullabilityState.NotNull);

            var domainConstructor = typeof(GridFSFileInfoSerializer<>).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(c => c.IsAssembly);
            AssertParameters(domainConstructor);
            Param(domainConstructor, "domain").ReadState.Should().Be(NullabilityState.NotNull);

            var create = Method(typeof(GridFSFileInfo).Assembly.GetType("MongoDB.Driver.GridFS.GridFSIdFilter"), "Create", typeof(string), typeof(BsonValue));
            AssertParameters(create);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);

            foreach (var type in new[] { typeof(GridFSChunkException), typeof(GridFSFileNotFoundException) })
            {
                foreach (var formatMessage in Methods(type, "FormatMessage"))
                {
                    AssertParameters(formatMessage);
                    Return(formatMessage).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                }
            }
        }

        [Fact]
        public void GridFS_options_behavior()
        {
            var options = new GridFSBucketOptions();
            options.BucketName.Should().Be("fs");
            options.ChunkSizeBytes.Should().Be(255 * 1024);
            options.ReadConcern.Should().BeNull();
            options.ReadPreference.Should().BeNull();
            options.WriteConcern.Should().BeNull();
            ImmutableGridFSBucketOptions.Defaults.ReadConcern.Should().BeNull();
            ImmutableGridFSBucketOptions.Defaults.ReadPreference.Should().BeNull();
            ImmutableGridFSBucketOptions.Defaults.WriteConcern.Should().BeNull();
            ImmutableGridFSBucketOptions.Defaults.BucketName.Should().Be("fs");
            ImmutableGridFSBucketOptions.Defaults.SerializerRegistry.Should().BeSameAs(BsonSerializer.SerializerRegistry);

            // the concerns are plain settable: null resets to "inherit the database setting" and is copied both ways
            var set = new GridFSBucketOptions { ReadConcern = ReadConcern.Majority, ReadPreference = ReadPreference.Secondary, WriteConcern = WriteConcern.WMajority };
            set.ReadConcern = null;
            set.ReadConcern.Should().BeNull();
            var immutable = new ImmutableGridFSBucketOptions(set);
            immutable.ReadConcern.Should().BeNull();
            immutable.ReadPreference.Should().Be(ReadPreference.Secondary);
            new GridFSBucketOptions(immutable).WriteConcern.Should().Be(WriteConcern.WMajority);
            new GridFSBucketOptions(set).ReadConcern.Should().BeNull();

            // guards: BucketName and the copy constructors
            Record.Exception(() => new GridFSBucketOptions { BucketName = null }).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            Record.Exception(() => new GridFSBucketOptions { BucketName = "" }).Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("value");
            Record.Exception(() => new GridFSBucketOptions((GridFSBucketOptions)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("other");
            Record.Exception(() => new GridFSBucketOptions((ImmutableGridFSBucketOptions)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("other");
            Record.Exception(() => new ImmutableGridFSBucketOptions(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("other");

            new GridFSUploadOptions().Metadata.Should().BeNull();
            new GridFSUploadOptions { Metadata = null }.Metadata.Should().BeNull();
            new GridFSFindOptions<ObjectId>().Sort.Should().BeNull();
            new GridFSFindOptions<ObjectId> { Sort = null }.Sort.Should().BeNull();
            new GridFSFindOptions().Sort.Should().BeNull();
            new GridFSDownloadOptions().Seekable.Should().NotHaveValue();
            new GridFSDownloadByNameOptions().Revision.Should().Be(-1);
        }

        [Fact]
        public void GridFS_exceptions_behavior()
        {
            // 1e shapes: a null message or inner exception is tolerated (System.Exception supplies its default message)
            new GridFSException(null).Message.Should().NotBeNullOrEmpty();
            new GridFSException("m", null).InnerException.Should().BeNull();
            new GridFSException("m", new InvalidOperationException()).InnerException.Should().BeOfType<InvalidOperationException>();
            typeof(GridFSException).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Should().BeEmpty("there is no serialization constructor");

            new GridFSChunkException(1, 2, "missing").Message.Should().Be("GridFS chunk 2 of file id 1 is missing.");
            new GridFSFileNotFoundException(1).Message.Should().Be("GridFS file not found: file id 1.");
            new GridFSFileNotFoundException("f", 3).Message.Should().Be("GridFS file not found: revision 3 of filename \"f\".");
            Record.Exception(() => new GridFSChunkException(null, 0, "missing")).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("id");
            Record.Exception(() => new GridFSChunkException(1, 0, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("reason");
            Record.Exception(() => new GridFSFileNotFoundException((BsonValue)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("id");
            Record.Exception(() => new GridFSFileNotFoundException(null, 1)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("filename");
        }

        [Fact]
        public void GridFS_file_info_and_serializers_behavior()
        {
            var id = ObjectId.GenerateNewId();
            var uploadDate = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
            var document = new BsonDocument { { "_id", id }, { "filename", "f" }, { "length", 0L }, { "chunkSize", 1 }, { "uploadDate", uploadDate } };
            var serializer = new GridFSFileInfoSerializer<ObjectId>();
            var fileInfo = new GridFSFileInfo<ObjectId>(document, serializer);
            fileInfo.Metadata.Should().BeNull(); // absent: the GetValue default
            fileInfo.Filename.Should().Be("f");
            fileInfo.Id.Should().Be(id);
            fileInfo.Length.Should().Be(0);
            fileInfo.ChunkSizeBytes.Should().Be(1);
            fileInfo.UploadDateTime.Should().Be(uploadDate);
            fileInfo.BackingDocument.Should().BeSameAs(document);
            var compat = new GridFSFileInfo(document);
            compat.Metadata.Should().BeNull();
            compat.Filename.Should().Be("f");
            compat.Id.Should().Be(id);

            var metadata = new BsonDocument("a", 1);
            new GridFSFileInfo<ObjectId>(document.DeepClone().AsBsonDocument.Add("metadata", metadata), serializer).Metadata.Should().Be(metadata);
            new GridFSFileInfo(document.DeepClone().AsBsonDocument.Add("metadata", metadata)).Metadata.Should().Be(metadata);

            // Filename is non-null by the GridFS spec (every upload path writes it): a file document without one throws, and only a
            // third-party document storing BSON null reads null (unflagged, unchanged)
            var noFilename = new BsonDocument(document);
            noFilename.Remove("filename");
            Record.Exception(() => new GridFSFileInfo<ObjectId>(noFilename, serializer).Filename).Should().BeOfType<KeyNotFoundException>();
            Record.Exception(() => new GridFSFileInfo(noFilename).Filename).Should().BeOfType<KeyNotFoundException>();
            new GridFSFileInfo<ObjectId>(new BsonDocument(document).Set("filename", BsonNull.Value), serializer).Filename.Should().BeNull();

            // guards
            Record.Exception(() => new GridFSFileInfo<ObjectId>(null, serializer)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("backingDocument");
            Record.Exception(() => new GridFSFileInfo<ObjectId>(document, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("serializer");
            Record.Exception(() => new GridFSFileInfo(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("backingDocument");
            Record.Exception(() => new GridFSFileInfoSerializer<ObjectId>((IBsonSerializer<ObjectId>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("idSerializer");

            // M3: the serializers map BSON null to a null file info (and back), which is why their type argument is nullable
            foreach (var fileInfoSerializer in new IBsonSerializer[] { serializer, GridFSFileInfoSerializer.Instance })
            {
                using (var reader = new BsonDocumentReader(new BsonDocument("v", BsonNull.Value)))
                {
                    reader.ReadStartDocument();
                    reader.ReadName("v");
                    fileInfoSerializer.Deserialize(BsonDeserializationContext.CreateRoot(reader)).Should().BeNull();
                }

                var output = new BsonDocument();
                using (var writer = new BsonDocumentWriter(output))
                {
                    writer.WriteStartDocument();
                    writer.WriteName("v");
                    fileInfoSerializer.Serialize(BsonSerializationContext.CreateRoot(writer), null);
                    writer.WriteEndDocument();
                }

                output["v"].Should().Be(BsonNull.Value);
            }

            var createFilter = typeof(GridFSFileInfo).Assembly.GetType("MongoDB.Driver.GridFS.GridFSIdFilter").GetMethod("Create");
            createFilter.Invoke(null, new object[] { "_id", new BsonDocument("a", 1) }).Should().Be(BsonDocument.Parse("{ _id : { $eq : { a : 1 } } }"));
            Record.Exception(() => createFilter.Invoke(null, new object[] { "_id", null })).InnerException.Should().BeOfType<ArgumentNullException>();
        }

        // ---- Task 6: GridFS streams ----

        private static readonly Type[] s_gridFSStreamTypes =
        {
            typeof(DelegatingStream),
            typeof(GridFSDownloadStream<>),
            typeof(GridFSDownloadStream),
            typeof(GridFSUploadStream<>),
            typeof(GridFSUploadStream),
            typeof(GridFSDownloadStreamBase<>),
            typeof(GridFSForwardOnlyDownloadStream<>),
            typeof(GridFSSeekableDownloadStream<>),
            typeof(GridFSForwardOnlyUploadStream<>)
        };

        private static IMongoDatabase CreateGridFSDatabase(MongoDatabaseSettings settings, Mock<IMongoDatabase> database = null)
        {
            var client = new Mock<IMongoClient> { DefaultValue = DefaultValue.Empty };
            client.SetupGet(c => c.Settings).Returns(new MongoClientSettings());
            database ??= new Mock<IMongoDatabase> { DefaultValue = DefaultValue.Mock };
            database.SetupGet(d => d.Client).Returns(client.Object);
            database.SetupGet(d => d.DatabaseNamespace).Returns(new DatabaseNamespace("database"));
            database.SetupGet(d => d.Settings).Returns(settings);
            return database.Object;
        }

        [Fact]
        public void GridFS_stream_overrides_match_the_BCL_Stream_members()
        {
            // net6.0+ BCL annotations: every override of a Stream/object member declares the nullability of the member it overrides
            // (CS8764/CS8765 otherwise; net472's BCL is oblivious, so only these TFMs can check it)
            var compared = new List<string>();
            foreach (var type in s_gridFSStreamTypes)
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    var baseDefinition = method.GetBaseDefinition();
                    if (baseDefinition == method || (baseDefinition.DeclaringType != typeof(Stream) && baseDefinition.DeclaringType != typeof(object) && baseDefinition.DeclaringType != typeof(MarshalByRefObject)))
                    {
                        continue;
                    }

                    var label = $"{type.Name}.{method.Name}({string.Join(",", method.GetParameters().Select(p => p.ParameterType.Name))})";
                    if (method.ReturnType != typeof(void) && !method.ReturnType.IsValueType)
                    {
                        Return(method).ReadState.Should().Be(Return(baseDefinition).ReadState, label + " return");
                        GenericArgumentStates(Return(method)).Should().Equal(GenericArgumentStates(Return(baseDefinition)), label + " return type arguments");
                    }

                    var parameters = method.GetParameters();
                    var baseParameters = baseDefinition.GetParameters();
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (!parameters[i].ParameterType.IsValueType)
                        {
                            s_context.Create(parameters[i]).ReadState.Should().Be(s_context.Create(baseParameters[i]).ReadState, $"{label} parameter {parameters[i].Name}");
                        }
                    }

                    compared.Add(label);
                }
            }

            compared.Should().Contain(new[]
            {
                "DelegatingStream.BeginRead(Byte[],Int32,Int32,AsyncCallback,Object)",
                "DelegatingStream.BeginWrite(Byte[],Int32,Int32,AsyncCallback,Object)",
                "DelegatingStream.CopyToAsync(Stream,Int32,CancellationToken)",
                "DelegatingStream.CreateWaitHandle()",
                "DelegatingStream.EndRead(IAsyncResult)",
                "DelegatingStream.EndWrite(IAsyncResult)",
                "DelegatingStream.Equals(Object)",
                "DelegatingStream.Read(Byte[],Int32,Int32)",
                "DelegatingStream.ReadAsync(Byte[],Int32,Int32,CancellationToken)",
                "DelegatingStream.ToString()",
                "DelegatingStream.Write(Byte[],Int32,Int32)",
                "DelegatingStream.WriteAsync(Byte[],Int32,Int32,CancellationToken)",
                "GridFSDownloadStreamBase`1.Write(Byte[],Int32,Int32)",
                "GridFSForwardOnlyDownloadStream`1.ReadAsync(Byte[],Int32,Int32,CancellationToken)",
                "GridFSSeekableDownloadStream`1.Read(Byte[],Int32,Int32)",
                "GridFSForwardOnlyUploadStream`1.WriteAsync(Byte[],Int32,Int32,CancellationToken)"
            });
            compared.Count(c => c.StartsWith("DelegatingStream.")).Should().Be(32, "DelegatingStream overrides every Stream member it forwards");
            compared.Should().HaveCount(69, "DelegatingStream 32, GridFSDownloadStreamBase 9, forward-only download 7, seekable download 6, upload 15");

            // the ToString decision (row 203): DelegatingStream.ToString forwards the wrapped stream's object.ToString(), which the
            // BCL declares string?, so the override is string? (the '!'-free shape)
            Return(Method(typeof(DelegatingStream), "ToString", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(typeof(DelegatingStream), "Equals", typeof(object)), "obj").ReadState.Should().Be(NullabilityState.Nullable);
            var beginRead = Method(typeof(DelegatingStream), "BeginRead", typeof(byte[]), typeof(int), typeof(int), typeof(AsyncCallback), typeof(object));
            Param(beginRead, "buffer").ReadState.Should().Be(NullabilityState.NotNull);
            Param(beginRead, "callback").ReadState.Should().Be(NullabilityState.Nullable);
            Param(beginRead, "state").ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void GridFS_stream_public_surface_sweep()
        {
            // the public stream types: every reference position is non-null except the five BCL-forced positions of DelegatingStream
            // (the Equals and BeginRead/BeginWrite parameters) and the ToString return; no flow attributes (the abstract bases are
            // user-subclassable, and net472 subclassers cannot apply the internal polyfills)
            var allowed = new[]
            {
                "DelegatingStream.BeginRead.callback", "DelegatingStream.BeginRead.state",
                "DelegatingStream.BeginWrite.callback", "DelegatingStream.BeginWrite.state",
                "DelegatingStream.Equals.obj", "DelegatingStream.ToString.return"
            };
            var nullable = new List<string>();
            var notNull = 0;
            void Check(string key, ParameterInfo parameter, NullabilityInfo info)
            {
                FlowAttributes(parameter).Should().BeEmpty(key);
                if (info.ReadState == NullabilityState.Nullable)
                {
                    nullable.Add(key);
                }
                else
                {
                    info.ReadState.Should().Be(NullabilityState.NotNull, key);
                    notNull++;
                }
            }

            foreach (var type in new[] { typeof(DelegatingStream), typeof(GridFSDownloadStream<>), typeof(GridFSDownloadStream), typeof(GridFSUploadStream<>), typeof(GridFSUploadStream) })
            {
                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                foreach (var method in type.GetMethods(flags).Where(m => !m.IsSpecialName && (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly)))
                {
                    if (method.ReturnType != typeof(void) && !method.ReturnType.IsValueType && !method.ReturnType.IsGenericParameter)
                    {
                        Check($"{type.Name}.{method.Name}.return", method.ReturnParameter, Return(method));
                    }

                    foreach (var parameter in method.GetParameters().Where(p => !p.ParameterType.IsValueType))
                    {
                        Check($"{type.Name}.{method.Name}.{parameter.Name}", parameter, s_context.Create(parameter));
                    }
                }

                foreach (var constructor in type.GetConstructors(flags))
                {
                    foreach (var parameter in constructor.GetParameters().Where(p => !p.ParameterType.IsValueType))
                    {
                        Check($"{type.Name}..ctor.{parameter.Name}", parameter, s_context.Create(parameter));
                    }
                }

                foreach (var property in type.GetProperties(flags).Where(p => !p.PropertyType.IsValueType && !p.PropertyType.IsGenericParameter))
                {
                    s_context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{property.Name}");
                    notNull++;
                }
            }

            nullable.Should().BeEquivalentTo(allowed);
            notNull.Should().Be(26);

            // the public abstract members: FileInfo non-null, Id a bare (non-'?') TFileId, the compat wrappers non-null
            Property(typeof(GridFSDownloadStream<>), "FileInfo").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(GridFSDownloadStream), "FileInfo").ReadState.Should().Be(NullabilityState.NotNull);
            var id = typeof(GridFSUploadStream<>).GetProperty("Id");
            NullableFlag(id.CustomAttributes, id, 0).Should().Be(1, "GridFSUploadStream<TFileId>.Id is a bare TFileId");
            Param(typeof(GridFSDownloadStream).GetConstructors().Single(), "wrappedStream").ReadState.Should().Be(NullabilityState.NotNull);
            typeof(GridFSDownloadStream).GetConstructors().Single().IsPublic.Should().BeTrue("Ruling: the compat download stream constructor is public (the brief said internal)");
            typeof(GridFSUploadStream).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty();
            typeof(DelegatingStream).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty();
        }

        [Fact]
        public void GridFS_stream_internal_members()
        {
            var downloadBase = typeof(GridFSDownloadStreamBase<>);
            foreach (var name in new[] { "_binding", "_bucket", "_fileInfo" })
            {
                Field(downloadBase, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Property(downloadBase, "Binding").ReadState.Should().Be(NullabilityState.NotNull);
            Property(downloadBase, "Bucket").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(downloadBase.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single());

            var forwardOnly = typeof(GridFSForwardOnlyDownloadStream<>);
            Field(forwardOnly, "_cursor").ReadState.Should().Be(NullabilityState.Nullable, "null until the first batch is requested");
            Field(forwardOnly, "_batch").ReadState.Should().Be(NullabilityState.Nullable, "null until the first batch is processed");
            Field(forwardOnly, "_idAsBsonValue").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(forwardOnly.GetConstructors().Single());
            AssertParameters(Methods(forwardOnly, "ProcessNextBatch").Single(), "batch");
            Return(Methods(forwardOnly, "CreateFirstBatchOperation").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            var seekable = typeof(GridFSSeekableDownloadStream<>);
            Field(seekable, "_chunk").ReadState.Should().Be(NullabilityState.Nullable, "loaded on demand");
            Field(seekable, "_idAsBsonValue").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(seekable.GetConstructors().Single());
            var getChunkHelper = Methods(seekable, "GetChunkHelper").Single();
            AssertParameters(getChunkHelper);
            Return(getChunkHelper).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(seekable, "CreateGetChunkOperation").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            var upload = typeof(GridFSForwardOnlyUploadStream<>);
            Field(upload, "_metadata").ReadState.Should().Be(NullabilityState.Nullable, "GridFSUploadOptions.Metadata is optional");
            foreach (var name in new[] { "_batch", "_binding", "_bucket", "_filename", "_idAsBsonValue", "s_completedTask" })
            {
                Field(upload, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            var idField = upload.GetField("_id", BindingFlags.NonPublic | BindingFlags.Instance);
            NullableFlag(idField.CustomAttributes, idField, 0).Should().Be(1, "_id is a bare TFileId");
            AssertParameters(upload.GetConstructors().Single(), "metadata");
            foreach (var name in new[] { "CreateAbortOperation", "CreateFilesCollectionDocument", "CreateWriteBatchChunkDocuments", "GetChunksCollection", "GetCollection", "GetFilesCollection" })
            {
                var method = Methods(upload, name).Single();
                AssertParameters(method);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            foreach (var type in new[] { typeof(DelegatingStream), typeof(GridFSDownloadStream), typeof(GridFSUploadStream) })
            {
                Field(type, "_wrappedStream").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }
            AssertParameters(typeof(DelegatingStream).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single());
            AssertParameters(typeof(GridFSUploadStream).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single());
        }

        [Fact]
        public void GridFS_streams_behavior()
        {
            // DelegatingStream forwards the BCL-nullable positions unchanged
            var memory = new MemoryStream();
            memory.Write(new byte[] { 1, 2, 3 }, 0, 3);
            memory.Position = 0;
            using (var delegating = new DelegatingStream(memory))
            {
                delegating.Equals(null).Should().BeFalse();
                delegating.Equals(memory).Should().BeTrue();
                delegating.ToString().Should().Be(memory.ToString());
                var buffer = new byte[1];
                delegating.EndRead(delegating.BeginRead(buffer, 0, 1, null, null)).Should().Be(1);
                buffer[0].Should().Be(1);
                delegating.EndWrite(delegating.BeginWrite(new byte[] { 9 }, 0, 1, null, null));
                memory.ToArray().Should().Equal(1, 9, 3);
            }

            var id = ObjectId.GenerateNewId();
            var database = CreateGridFSDatabase(new MongoDatabaseSettings { WriteConcern = WriteConcern.WMajority });
            var bucket = new GridFSBucket<ObjectId>(database);
            var fileInfo = new GridFSFileInfo<ObjectId>(new BsonDocument { { "_id", id }, { "length", 0L }, { "chunkSize", 4 } }, new GridFSFileInfoSerializer<ObjectId>());

            // download streams: FileInfo is the non-null file info they were created with; _chunk/_cursor/_batch start null
            var seekable = new GridFSSeekableDownloadStream<ObjectId>(bucket, new Mock<IReadBinding>().Object, fileInfo);
            seekable.FileInfo.Should().BeSameAs(fileInfo);
            seekable.Position.Should().Be(0);
            typeof(GridFSSeekableDownloadStream<ObjectId>).GetField("_chunk", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(seekable).Should().BeNull();
            seekable.Read(new byte[1], 0, 1).Should().Be(0); // an empty file never loads a chunk
            Record.Exception(() => seekable.Read(null, 0, 0)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("buffer");

            var forwardOnly = new GridFSForwardOnlyDownloadStream<ObjectId>(bucket, new Mock<IReadBinding>().Object, fileInfo);
            forwardOnly.FileInfo.Should().BeSameAs(fileInfo);
            forwardOnly.Position.Should().Be(0);
            typeof(GridFSForwardOnlyDownloadStream<ObjectId>).GetField("_cursor", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(forwardOnly).Should().BeNull();
            typeof(GridFSForwardOnlyDownloadStream<ObjectId>).GetField("_batch", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(forwardOnly).Should().BeNull();
            forwardOnly.Read(new byte[1], 0, 1).Should().Be(0);
            Record.Exception(() => forwardOnly.ReadAsync(null, 0, 0, CancellationToken.None).GetAwaiter().GetResult()).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("buffer");

            // the compat download stream (public constructor) builds its non-null FileInfo from the wrapped stream's backing document;
            // its unguarded wrappedStream is non-null by convention (a null is stored and fails on first use, unchanged)
            var bsonBucket = new GridFSBucket<BsonValue>(database);
            var bsonFileInfo = new GridFSFileInfo<BsonValue>(fileInfo.BackingDocument, new GridFSFileInfoSerializer<BsonValue>());
            var compat = new GridFSDownloadStream(new GridFSSeekableDownloadStream<BsonValue>(bsonBucket, new Mock<IReadBinding>().Object, bsonFileInfo));
            compat.FileInfo.BackingDocument.Should().BeSameAs(fileInfo.BackingDocument);
            compat.FileInfo.Id.Should().Be(id);
            Record.Exception(() => new GridFSDownloadStream(null).FileInfo).Should().BeOfType<NullReferenceException>();

            // upload stream: a null metadata is omitted from the files document; Id is the bare TFileId it was created with
            var upload = new GridFSForwardOnlyUploadStream<ObjectId>(bucket, new Mock<IWriteBinding>().Object, id, "f", null, 4, 1);
            upload.Id.Should().Be(id);
            upload.Length.Should().Be(0);
            new GridFSUploadStream(upload).Id.Should().Be(id);
            var createFilesDocument = typeof(GridFSForwardOnlyUploadStream<ObjectId>).GetMethod("CreateFilesCollectionDocument", BindingFlags.NonPublic | BindingFlags.Instance);
            var filesDocument = (BsonDocument)createFilesDocument.Invoke(upload, null);
            filesDocument["filename"].Should().Be((BsonValue)"f");
            filesDocument.Contains("metadata").Should().BeFalse();
            var withMetadata = new GridFSForwardOnlyUploadStream<ObjectId>(bucket, new Mock<IWriteBinding>().Object, id, "f", new BsonDocument("a", 1), 4, 1);
            ((BsonDocument)createFilesDocument.Invoke(withMetadata, null))["metadata"].Should().Be(new BsonDocument("a", 1));
        }

        [Fact]
        public void GridFS_upload_stream_settings_reads_behavior()
        {
            // M4: the upload stream falls back to IMongoDatabase.Settings.WriteConcern; product databases have it set
            // (MongoClient.GetDatabase applies the defaults), a third-party IMongoDatabase whose settings were never defaulted passes
            // null on to the guarded setters, which throw as before
            var getCollection = typeof(GridFSForwardOnlyUploadStream<ObjectId>).GetMethod("GetCollection", BindingFlags.NonPublic | BindingFlags.Instance);
            var createAbortOperation = typeof(GridFSForwardOnlyUploadStream<ObjectId>).GetMethod("CreateAbortOperation", BindingFlags.NonPublic | BindingFlags.Instance);
            var id = ObjectId.GenerateNewId();

            var databaseMock = new Mock<IMongoDatabase> { DefaultValue = DefaultValue.Mock };
            MongoCollectionSettings captured = null;
            databaseMock.Setup(d => d.GetCollection<BsonDocument>(It.IsAny<string>(), It.IsAny<MongoCollectionSettings>()))
                .Callback<string, MongoCollectionSettings>((_, s) => captured = s)
                .Returns(new Mock<IMongoCollection<BsonDocument>>().Object);
            var defaulted = CreateGridFSDatabase(new MongoDatabaseSettings { WriteConcern = WriteConcern.WMajority }, databaseMock);
            var upload = new GridFSForwardOnlyUploadStream<ObjectId>(new GridFSBucket<ObjectId>(defaulted), new Mock<IWriteBinding>().Object, id, "f", null, 4, 1);
            getCollection.Invoke(upload, new object[] { "chunks" });
            captured.WriteConcern.Should().Be(WriteConcern.WMajority);
            ((BulkMixedWriteOperation)createAbortOperation.Invoke(upload, null)).WriteConcern.Should().Be(WriteConcern.WMajority);

            var bucketOverride = new GridFSBucket<ObjectId>(defaulted, new GridFSBucketOptions { WriteConcern = WriteConcern.W2 });
            var overridden = new GridFSForwardOnlyUploadStream<ObjectId>(bucketOverride, new Mock<IWriteBinding>().Object, id, "f", null, 4, 1);
            getCollection.Invoke(overridden, new object[] { "files" });
            captured.WriteConcern.Should().Be(WriteConcern.W2);

            var undefaulted = CreateGridFSDatabase(new MongoDatabaseSettings());
            var hole = new GridFSForwardOnlyUploadStream<ObjectId>(new GridFSBucket<ObjectId>(undefaulted), new Mock<IWriteBinding>().Object, id, "f", null, 4, 1);
            Record.Exception(() => getCollection.Invoke(hole, new object[] { "chunks" })).InnerException.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            Record.Exception(() => createAbortOperation.Invoke(hole, null)).InnerException.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
        }

        // ---- Task 7: GridFS buckets ----

        private static readonly Type[] s_gridFSBucketTypes = { typeof(IGridFSBucket<>), typeof(IGridFSBucket), typeof(GridFSBucket<>), typeof(GridFSBucket) };

        [Fact]
        public void GridFS_bucket_public_surface_sweep()
        {
            // every reference-typed public parameter and result of the two bucket interfaces and their implementations is non-null
            // except the options parameters (every body coalesces a null to the default options) and the constructor options
            // (null selects ImmutableGridFSBucketOptions.Defaults); TFileId id stays a bare caller-chosen generic; no flow attributes
            // (outside implementers on net472 cannot apply the internal polyfills)
            var failures = new List<string>();
            var visited = new List<string>();
            var nullableCounts = new Dictionary<Type, int>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (var type in s_gridFSBucketTypes)
            {
                nullableCounts[type] = 0;
                foreach (var property in type.GetProperties(flags))
                {
                    CheckPosition(s_context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable: Array.Empty<string>());
                }

                foreach (var method in type.GetMethods(flags).Where(m => !m.IsSpecialName).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(Return(methodInfo), $"{type.Name}.{method.Name}()", visited, failures, nullable: Array.Empty<string>());
                        FlowAttributes(methodInfo.ReturnParameter).Should().BeEmpty($"{type.Name}.{method.Name} return");
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        var key = $"{type.Name}.{method.Name}({parameter.Name})";
                        FlowAttributes(parameter).Should().BeEmpty(key);
                        var info = s_context.Create(parameter);
                        CheckPosition(info, key, visited, failures, nullable: parameter.Name == "options" ? new[] { key } : Array.Empty<string>());
                        if (!info.Type.IsValueType && !info.Type.IsGenericParameter && info.ReadState == NullabilityState.Nullable)
                        {
                            nullableCounts[type]++;
                        }

                        if (parameter.ParameterType.IsGenericParameter)
                        {
                            parameter.Name.Should().Be("id");
                            NullableFlag(parameter, 0).Should().Be(1, $"{key} is a bare TFileId");
                        }
                    }
                }
            }

            failures.Should().BeEmpty();
            nullableCounts[typeof(IGridFSBucket<>)].Should().Be(20);
            nullableCounts[typeof(IGridFSBucket)].Should().Be(8);
            nullableCounts[typeof(GridFSBucket<>)].Should().Be(21, "the 20 interface options and the constructor options");
            nullableCounts[typeof(GridFSBucket)].Should().Be(15, "the 8 interface options, the 6 BsonValue-id overload options and the constructor options");

            // the interface shape the counts rely on: 28 members, 20 of them with an 'options = null' default (compat: 8 of 8)
            typeof(IGridFSBucket<>).GetMembers(flags).Where(m => !(m is MethodInfo mi && mi.IsSpecialName)).Should().HaveCount(28);
            typeof(IGridFSBucket<>).GetMethods(flags).Count(m => m.GetParameters().Any(p => p.Name == "options" && p.HasDefaultValue && p.DefaultValue == null)).Should().Be(20);
            typeof(IGridFSBucket).GetMethods(flags).Count(m => m.GetParameters().Any(p => p.Name == "options" && p.HasDefaultValue && p.DefaultValue == null)).Should().Be(8);

            // the sweep is not vacuous
            visited.Should().Contain(new[]
            {
                "IGridFSBucket`1.Database", "IGridFSBucket`1.Options", "IGridFSBucket`1.Find(filter)", "IGridFSBucket`1.Find()", "IGridFSBucket`1.FindAsync()",
                "IGridFSBucket`1.DownloadAsBytesByName(filename)", "IGridFSBucket`1.DownloadToStream(destination)", "IGridFSBucket`1.Rename(newFilename)",
                "IGridFSBucket`1.UploadFromBytes(source)", "IGridFSBucket`1.UploadFromStream(source)", "IGridFSBucket`1.OpenDownloadStream()", "IGridFSBucket`1.OpenUploadStreamAsync()",
                "IGridFSBucket.Find(filter)", "IGridFSBucket.OpenUploadStream(filename)", "IGridFSBucket.UploadFromBytes(source)",
                "GridFSBucket`1..ctor(database)", "GridFSBucket`1.DownloadAsBytes()",
                "GridFSBucket..ctor(database)", "GridFSBucket.Delete(id)", "GridFSBucket.Rename(id)", "GridFSBucket.Rename(newFilename)", "GridFSBucket.OpenDownloadStream()",
                "GridFSBucket.DownloadToStream(destination)", "GridFSBucket.Find()"
            });
        }

        [Fact]
        public void GridFS_bucket_implementations_match_their_interfaces()
        {
            // CS8766/CS8767 otherwise; the compat bucket implements IGridFSBucket itself and IGridFSBucket<ObjectId> through its base
            // GridFSBucket<ObjectId> (covered by the open generic check: a closed check of the compat GridFSBucket against
            // IGridFSBucket<ObjectId> fails on net6.0, whose NullabilityInfoContext reads ObjectId in the Find return as Nullable)
            var genericInterface = typeof(GridFSBucket<>).GetInterfaces().Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IGridFSBucket<>));
            AssertInterfaceParity(typeof(GridFSBucket<>), genericInterface);
            AssertInterfaceParity(typeof(GridFSBucket), typeof(IGridFSBucket));
            typeof(GridFSBucket).GetInterfaceMap(typeof(IGridFSBucket<ObjectId>)).TargetMethods.Should().OnlyContain(m => m.DeclaringType == typeof(GridFSBucket<ObjectId>));

            // the interface and the implementation agree position by position, including the options (an explicit check: the parity
            // helper would also pass if both were oblivious)
            foreach (var interfaceMethod in typeof(IGridFSBucket<>).GetMethods())
            {
                var implementation = typeof(GridFSBucket<>).GetMethods().Single(m => m.Name == interfaceMethod.Name && m.GetParameters().Length == interfaceMethod.GetParameters().Length);
                foreach (var parameter in implementation.GetParameters().Where(p => p.Name == "options"))
                {
                    s_context.Create(parameter).ReadState.Should().Be(NullabilityState.Nullable, $"GridFSBucket`1.{implementation.Name}");
                }
            }

            // sync/async pairs are annotated identically, and the compat BsonValue-id overloads mirror the generic members they forward to
            foreach (var type in s_gridFSBucketTypes)
            {
                foreach (var asyncMethod in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.EndsWith("Async")))
                {
                    var parameterNames = asyncMethod.GetParameters().Select(p => p.Name).ToArray();
                    var syncMethod = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                        .Single(m => m.Name == asyncMethod.Name.Substring(0, asyncMethod.Name.Length - 5) && m.GetParameters().Select(p => p.Name).SequenceEqual(parameterNames) && m.GetParameters()[0].ParameterType == asyncMethod.GetParameters()[0].ParameterType);
                    foreach (var parameter in asyncMethod.GetParameters().Where(p => !p.ParameterType.IsValueType && !p.ParameterType.IsGenericParameter))
                    {
                        s_context.Create(parameter).ReadState.Should().Be(Param(syncMethod, parameter.Name).ReadState, $"{type.Name}.{asyncMethod.Name}({parameter.Name}) vs {syncMethod.Name}");
                    }
                }
            }

            foreach (var compatMethod in typeof(GridFSBucket).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.GetParameters().FirstOrDefault()?.ParameterType == typeof(BsonValue)))
            {
                var generic = typeof(GridFSBucket<>).GetMethods().Single(m => m.Name == compatMethod.Name && m.GetParameters().Select(p => p.Name).SequenceEqual(compatMethod.GetParameters().Select(p => p.Name)));
                Param(compatMethod, "id").ReadState.Should().Be(NullabilityState.NotNull, $"GridFSBucket.{compatMethod.Name}(BsonValue id) forwards to the guarded generic id");
                foreach (var parameter in compatMethod.GetParameters().Skip(1).Where(p => !p.ParameterType.IsValueType))
                {
                    s_context.Create(parameter).ReadState.Should().Be(Param(generic, parameter.Name).ReadState, $"GridFSBucket.{compatMethod.Name}({parameter.Name})");
                }
                if (compatMethod.ReturnType != typeof(void) && compatMethod.ReturnType != typeof(Task))
                {
                    Return(compatMethod).ReadState.Should().Be(NullabilityState.NotNull, $"GridFSBucket.{compatMethod.Name}");
                }
            }
        }

        [Fact]
        public void GridFS_bucket_internal_members()
        {
            var bucket = typeof(GridFSBucket<>);
            foreach (var name in new[] { "_cluster", "_database", "_ensureIndexesSemaphore", "_idSerializationInfo", "_options" })
            {
                Field(bucket, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            // M3: the GridFSFileInfoSerializer<TFileId> (an IBsonSerializer<GridFSFileInfo<TFileId>?>, row 199) is cast once, where the
            // constructor stores it (rows 135/141 form), because every consumer (the typed RenderArgs and the three FindOperation
            // constructors) takes an IBsonSerializer<GridFSFileInfo<TFileId>>: the field keeps its non-null type argument
            var fileInfoSerializer = Field(bucket, "_fileInfoSerializer");
            fileInfoSerializer.ReadState.Should().Be(NullabilityState.NotNull);
            fileInfoSerializer.GenericTypeArguments.Single().ReadState.Should().Be(NullabilityState.NotNull);

            // every non-public method: non-null parameters and results, except the nullable read concern fallback (M4: every consumer
            // is an oblivious FindOperation.ReadConcern) and the nullable MongoClientSettings.TranslationOptions passed through
            var nullable = new[]
            {
                "GridFSBucket`1.GetReadConcern()", "GridFSBucket`1.CreateFindOperation(translationOptions)",
                "GridFSBucket.WrapFilter(translationOptions)", "GridFSBucket.WrapFindOptions(options)", "GridFSBucket.WrapFindOptions(translationOptions)", "GridFSBucket.WrapFindOptions()"
            };
            var visited = new List<string>();
            var failures = new List<string>();
            foreach (var type in new[] { typeof(GridFSBucket<>), typeof(GridFSBucket), typeof(IGridFSBucketExtensions) })
            {
                // (compiler-generated base-call proxies of the async compat members, <>n__N, are skipped)
                foreach (var method in type.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => !m.Name.StartsWith("<")))
                {
                    if (method.ReturnType != typeof(void))
                    {
                        CheckPosition(Return(method), $"{type.Name}.{method.Name}()", visited, failures, nullable: nullable);
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        CheckPosition(s_context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})", visited, failures, nullable: nullable);
                    }
                }
            }

            failures.Should().BeEmpty();
            visited.Should().Contain(nullable);
            visited.Should().Contain(new[]
            {
                "GridFSBucket`1.GetFileInfo()", "GridFSBucket`1.GetFileInfoAsync()", "GridFSBucket`1.GetFileInfoByName(filename)", "GridFSBucket`1.GetFileInfoByNameAsync()",
                "GridFSBucket`1.CreateDownloadStream(options)", "GridFSBucket`1.CreateDownloadStream(fileInfo)", "GridFSBucket`1.CreateUploadStream(filename)", "GridFSBucket`1.CreateUploadStream(options)",
                "GridFSBucket`1.DownloadToStreamHelper(destination)", "GridFSBucket`1.DownloadAsBytesHelperAsync(options)", "GridFSBucket`1.CreateFindOperation(filter)", "GridFSBucket`1.CreateFindOperation(options)",
                "GridFSBucket`1.CreateCreateChunksCollectionIndexesOperation()", "GridFSBucket`1.CreateCreateFilesCollectionIndexesOperation()", "GridFSBucket`1.CreateDropCollectionOperation()",
                "GridFSBucket`1.GetSingleServerReadBinding()", "GridFSBucket`1.GetSingleServerReadBindingAsync()", "GridFSBucket`1.ListIndexes()",
                "GridFSBucket.WrapFilter()", "GridFSBucket.WrapFilter(filter)", "GridFSBucket.TransformFileInfos(fileInfos)",
                "IGridFSBucketExtensions.GetChunksCollectionNamespace()", "IGridFSBucketExtensions.GetFilesCollectionNamespace(bucket)", "IGridFSBucketExtensions.GetMessageEncoderSettings()"
            });
        }

        [Fact]
        public void GridFS_bucket_behavior()
        {
            var settings = new MongoDatabaseSettings { ReadConcern = ReadConcern.Majority, WriteConcern = WriteConcern.WMajority };
            var database = CreateGridFSDatabase(settings);

            // constructing a bucket does not connect; null options select the defaults
            var bucket = new GridFSBucket(database, null);
            bucket.Options.Should().BeSameAs(ImmutableGridFSBucketOptions.Defaults);
            bucket.Options.BucketName.Should().Be("fs");
            bucket.Database.Should().BeSameAs(database);
            new GridFSBucket<ObjectId>(database).Options.ReadConcern.Should().BeNull();
            Record.Exception(() => new GridFSBucket<ObjectId>(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("database");
            Record.Exception(() => new GridFSBucket(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("database");

            // the guards fire before any I/O (the mocked client has no cluster)
            var generic = new GridFSBucket<ObjectId>(database);
            Record.Exception(() => generic.Find(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("filter");
            Record.Exception(() => bucket.Find((FilterDefinition<GridFSFileInfo>)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("filter");
            Record.Exception(() => bucket.Delete(default(BsonValue))).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("id");
            Record.Exception(() => bucket.DeleteAsync(default(BsonValue)).GetAwaiter().GetResult()).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("id");
            Record.Exception(() => bucket.Rename(new BsonObjectId(ObjectId.GenerateNewId()), null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("newFilename");
            Record.Exception(() => bucket.DownloadToStream(ObjectId.GenerateNewId(), null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("destination");
            Record.Exception(() => bucket.DownloadAsBytesByName(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("filename");
            Record.Exception(() => bucket.UploadFromBytes("f", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("source");
            Record.Exception(() => bucket.OpenUploadStream(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("filename");
            Record.Exception(() => new GridFSBucket<BsonValue>(database).DownloadAsBytes(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("id");

            // the find operation renders the filter and the optional sort through the typed RenderArgs (M3 cast); a null sort is omitted
            var createFindOperation = typeof(GridFSBucket<ObjectId>).GetMethod("CreateFindOperation", BindingFlags.NonPublic | BindingFlags.Instance);
            var filter = Builders<GridFSFileInfo<ObjectId>>.Filter.Eq(x => x.Filename, "f");
            var sorted = (FindOperation<GridFSFileInfo<ObjectId>>)createFindOperation.Invoke(generic, new object[] { filter, new GridFSFindOptions<ObjectId> { Sort = Builders<GridFSFileInfo<ObjectId>>.Sort.Descending(x => x.UploadDateTime) }, null });
            sorted.Filter.Should().Be(new BsonDocument("filename", "f"));
            sorted.Sort.Should().Be(new BsonDocument("uploadDate", -1));
            sorted.ReadConcern.Should().Be(ReadConcern.Majority);
            sorted.ResultSerializer.Should().BeOfType<GridFSFileInfoSerializer<ObjectId>>();
            ((FindOperation<GridFSFileInfo<ObjectId>>)createFindOperation.Invoke(generic, new object[] { filter, new GridFSFindOptions<ObjectId>(), null })).Sort.Should().BeNull();

            // the compat bucket wraps its filter and options through GridFSFileInfoSerializer.Instance (M3 cast); null options stay null
            var wrapFilter = typeof(GridFSBucket).GetMethod("WrapFilter", BindingFlags.NonPublic | BindingFlags.Instance);
            var wrapFindOptions = typeof(GridFSBucket).GetMethod("WrapFindOptions", BindingFlags.NonPublic | BindingFlags.Instance);
            var wrappedFilter = (FilterDefinition<GridFSFileInfo<ObjectId>>)wrapFilter.Invoke(bucket, new object[] { Builders<GridFSFileInfo>.Filter.Eq(x => x.Filename, "f"), null });
            wrappedFilter.Render(new RenderArgs<GridFSFileInfo<ObjectId>>(new GridFSFileInfoSerializer<ObjectId>(), BsonSerializer.SerializerRegistry)).Should().Be(new BsonDocument("filename", "f"));
            wrapFindOptions.Invoke(bucket, new object[] { null, null }).Should().BeNull();
            ((GridFSFindOptions<ObjectId>)wrapFindOptions.Invoke(bucket, new object[] { new GridFSFindOptions { Limit = 2 }, null })).Sort.Should().BeNull();
            var wrappedSort = ((GridFSFindOptions<ObjectId>)wrapFindOptions.Invoke(bucket, new object[] { new GridFSFindOptions { Sort = Builders<GridFSFileInfo>.Sort.Ascending(x => x.Filename) }, null })).Sort;
            wrappedSort.Render(new RenderArgs<GridFSFileInfo<ObjectId>>(new GridFSFileInfoSerializer<ObjectId>(), BsonSerializer.SerializerRegistry)).Should().Be(new BsonDocument("filename", 1));
        }

        [Fact]
        public void GridFS_bucket_settings_reads_behavior()
        {
            // M4: the bucket falls back to IMongoDatabase.Settings for each concern it leaves null; product databases have them set
            // (MongoClient.GetDatabase applies the defaults), a third-party IMongoDatabase whose settings were never defaulted passes null on
            var getReadConcern = typeof(GridFSBucket<ObjectId>).GetMethod("GetReadConcern", BindingFlags.NonPublic | BindingFlags.Instance);
            var defaulted = CreateGridFSDatabase(new MongoDatabaseSettings { ReadConcern = ReadConcern.Majority, WriteConcern = WriteConcern.WMajority });
            var undefaulted = CreateGridFSDatabase(new MongoDatabaseSettings());
            var bucket = new GridFSBucket<ObjectId>(defaulted);
            var overridden = new GridFSBucket<ObjectId>(defaulted, new GridFSBucketOptions { ReadConcern = ReadConcern.Local, WriteConcern = WriteConcern.W2 });
            var hole = new GridFSBucket<ObjectId>(undefaulted);

            getReadConcern.Invoke(bucket, null).Should().Be(ReadConcern.Majority);
            getReadConcern.Invoke(overridden, null).Should().Be(ReadConcern.Local);
            getReadConcern.Invoke(hole, null).Should().BeNull("GetReadConcern returns ReadConcern? (its consumers are the oblivious FindOperation.ReadConcern setters)");

            // write concerns go to the Core operations: the database's when the bucket leaves it null, the bucket's otherwise
            bucket.CreateCreateChunksCollectionIndexesOperation().WriteConcern.Should().Be(WriteConcern.WMajority);
            bucket.CreateCreateFilesCollectionIndexesOperation().WriteConcern.Should().Be(WriteConcern.WMajority);
            overridden.CreateCreateChunksCollectionIndexesOperation().WriteConcern.Should().Be(WriteConcern.W2);
            var collectionNamespace = new CollectionNamespace("database", "fs.files");
            bucket.CreateDropCollectionOperation(collectionNamespace, new MessageEncoderSettings()).WriteConcern.Should().Be(WriteConcern.WMajority);

            // the hole: the null reaches the Core operations as before (guarded setters throw; DropCollectionOperation stores it)
            Record.Exception(() => hole.CreateCreateChunksCollectionIndexesOperation()).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            hole.CreateDropCollectionOperation(collectionNamespace, new MessageEncoderSettings()).WriteConcern.Should().BeNull();
            Record.Exception(() => hole.Find(FilterDefinition<GridFSFileInfo<ObjectId>>.Empty, options: null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");

            // the read preference reaches the annotated ReadPreferenceServerSelector (the one '!' per read binding): null without a
            // default, before any server selection
            Record.Exception(() => new GridFSBucket<ObjectId>(defaulted).Find(FilterDefinition<GridFSFileInfo<ObjectId>>.Empty)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("readPreference");
            Record.Exception(() => new GridFSBucket<ObjectId>(defaulted).FindAsync(FilterDefinition<GridFSFileInfo<ObjectId>>.Empty).GetAwaiter().GetResult()).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("readPreference");
        }

        private sealed class FakeKmsConnector : IKmsConnector
        {
            public Stream Connect(KmsConnectionContext context, CancellationToken cancellationToken) => throw new NotSupportedException();

            public Task<Stream> ConnectAsync(KmsConnectionContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
        }
    }
}
#endif
