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
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.WireProtocol;
using MongoDB.Driver.Encryption;
using MongoDB.Driver.GeoJsonObjectModel;
using MongoDB.Driver.Search;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver GridFS, Atlas Search and Driver encryption types
    // (Pass 1m): annotations that encode a deliberate decision must be visible to consumers through reflection. These
    // tests never connect to a server (nothing here constructs a MongoClient with auto encryption) and do not register
    // anything in a global registry (the registries under test are fresh instances).
    public class NullableRootGridFsSearchEncryptionContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Param(MethodBase method, string name) =>
            __context.Create(method.GetParameters().Single(p => p.Name == name));

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                ?? type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
        }

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(field);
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
                __context.Create(parameter).ReadState.Should().Be(expected, $"{method.DeclaringType.Name}.{method.Name} parameter {parameter.Name}");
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

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                    GenericArgumentStates(__context.Create(targetParameters[j])).Should().Equal(GenericArgumentStates(__context.Create(interfaceParameters[j])), $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} type arguments vs {@interface.Name}");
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

        private static readonly CollectionNamespace __keyVaultNamespace = CollectionNamespace.FromFullName("keyvault.datakeys");

        private static Dictionary<string, IReadOnlyDictionary<string, object>> CreateKmsProviders() =>
            new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                { "local", new Dictionary<string, object> { { "key", new byte[96] } } }
            };

        // the unset-able reference options (M1: Optional<X?>); tlsOptions defaults to an empty dictionary and the only
        // consumer (LibMongoCryptControllerBase) guards it, so it keeps a non-null type argument (Ruling R1)
        private static readonly string[] __autoEncryptionOptionalNullable = { "extraOptions", "keyVaultClient", "schemaMap", "encryptedFieldsMap", "kmsConnector" };
        private static readonly string[] __autoEncryptionOptionalNotNull = { "keyVaultNamespace", "kmsProviders", "tlsOptions", "bypassAutoEncryption" };

        private static void AssertOptionalParameters(MethodBase method, int expectedOptionalCount)
        {
            var optionalParameters = method.GetParameters().Where(p => p.ParameterType.IsGenericType && p.ParameterType.GetGenericTypeDefinition() == typeof(Optional<>)).ToArray();
            optionalParameters.Should().HaveCount(expectedOptionalCount, $"{method.DeclaringType.Name}.{method.Name} Optional<> parameters");
            foreach (var parameter in optionalParameters)
            {
                var typeArgument = __context.Create(parameter).GenericTypeArguments[0];
                var typeArgumentType = parameter.ParameterType.GetGenericArguments()[0];
                if (typeArgumentType.IsGenericType && typeArgumentType.GetGenericTypeDefinition() == typeof(Nullable<>))
                {
                    typeArgument.ReadState.Should().Be(NullabilityState.Nullable, $"{method.Name} {parameter.Name} is Optional<value type?>");
                    continue;
                }

                var expected = __autoEncryptionOptionalNullable.Contains(parameter.Name) ? NullabilityState.Nullable : NullabilityState.NotNull;
                typeArgument.ReadState.Should().Be(expected, $"{method.Name} {parameter.Name} Optional<> type argument");
                if (typeArgumentType.IsGenericType)
                {
                    // dictionary keys and values are non-null all the way down
                    GenericArgumentStates(typeArgument).Where(s => s != NullabilityState.NotNull).Should().BeEmpty($"{method.Name} {parameter.Name} nested type arguments");
                }
            }

            foreach (var name in __autoEncryptionOptionalNullable.Concat(__autoEncryptionOptionalNotNull))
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
                var info = __context.Create(property);
                info.ReadState.Should().Be(nullableProperties.Contains(property.Name) ? NullabilityState.Nullable : NullabilityState.NotNull, property.Name);
                // dictionary keys, values and inner dictionaries are non-null all the way down
                GenericArgumentStates(info).Where(s => s != NullabilityState.NotNull).Should().BeEmpty($"{property.Name} type arguments");
            }

            // the fields behind the properties
            var nullableFields = new[] { "_encryptedFieldsMap", "_extraOptions", "_kmsConnector", "_keyVaultClient", "_schemaMap" };
            foreach (var field in type.GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Where(f => !f.FieldType.IsValueType))
            {
                __context.Create(field).ReadState.Should().Be(nullableFields.Contains(field.Name) ? NullabilityState.Nullable : NullabilityState.NotNull, field.Name);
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
            var subject = new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders);

            subject.KeyVaultClient.Should().BeNull();
            subject.KmsConnector.Should().BeNull();
            subject.ExtraOptions.Should().BeNull();
            subject.SchemaMap.Should().BeNull();
            subject.EncryptedFieldsMap.Should().BeNull();
            subject.TlsOptions.Should().NotBeNull().And.BeEmpty();
            subject.KeyVaultNamespace.Should().BeSameAs(__keyVaultNamespace);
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
                __keyVaultNamespace,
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
            var subject = new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders, tlsOptions: Optional.Create<IReadOnlyDictionary<string, SslSettings>>(null));

            subject.TlsOptions.Should().BeNull();
            subject.ToString().Should().Be("{ BypassAutoEncryption : False, KmsProviders : { \"local\" : \"<hidden>\" }, KeyVaultNamespace : \"keyvault.datakeys\" }");
            subject.Equals(new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders)).Should().BeFalse();
            subject.With().TlsOptions.Should().BeNull();
            new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders).With(tlsOptions: Optional.Create<IReadOnlyDictionary<string, SslSettings>>(null)).TlsOptions.Should().BeNull();
        }

        [Fact]
        public void AutoEncryptionOptions_guards()
        {
            var kmsProviders = CreateKmsProviders();

            var exception = Record.Exception(() => new AutoEncryptionOptions(null, kmsProviders));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("keyVaultNamespace");
            exception = Record.Exception(() => new AutoEncryptionOptions(__keyVaultNamespace, null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProviders");
            exception = Record.Exception(() => new AutoEncryptionOptions(__keyVaultNamespace, new Dictionary<string, IReadOnlyDictionary<string, object>> { { "local", null } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProvider");
            exception = Record.Exception(() => new AutoEncryptionOptions(__keyVaultNamespace, new Dictionary<string, IReadOnlyDictionary<string, object>> { { "local", new Dictionary<string, object> { { "key", null } } } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsProviderOption");
            exception = Record.Exception(() => new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders, extraOptions: new Dictionary<string, object> { { "mongocryptdURI", null } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("extraOptions");
            exception = Record.Exception(() => new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders, tlsOptions: new Dictionary<string, SslSettings> { { "local", null } }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("Value");
            var subject = new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders);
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
            var options = new AutoEncryptionOptions(__keyVaultNamespace, kmsProviders);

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
        private static readonly Type[] __searchLeafTypes =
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
        private static readonly string[] __searchLeafNullable =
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

        private static void CheckPosition(NullabilityInfo info, string key, ICollection<string> visited, ICollection<string> failures, bool checkWriteState = false)
        {
            if (info.Type.IsValueType || info.Type.IsGenericParameter)
            {
                return;
            }

            visited.Add(key);
            var expected = __searchLeafNullable.Contains(key) ? NullabilityState.Nullable : NullabilityState.NotNull;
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
            foreach (var type in __searchLeafTypes)
            {
                foreach (var property in type.GetProperties(flags))
                {
                    CheckPosition(__context.Create(property), $"{type.Name}.{property.Name}", visited, failures, checkWriteState: property.SetMethod?.IsPublic == true);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum))
                {
                    CheckPosition(__context.Create(field), $"{type.Name}.{field.Name}", visited, failures);
                }

                var methods = type.GetMethods(flags).Where(m => !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(__context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures);
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})", visited, failures);
                    }
                }
            }

            failures.Should().BeEmpty();
            visited.Should().Contain(__searchLeafNullable, "every allow-listed position exists");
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
            var info = __context.Create(property);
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

        private sealed class FakeKmsConnector : IKmsConnector
        {
            public Stream Connect(KmsConnectionContext context, CancellationToken cancellationToken) => throw new NotSupportedException();

            public Task<Stream> ConnectAsync(KmsConnectionContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
        }
    }
}
#endif
