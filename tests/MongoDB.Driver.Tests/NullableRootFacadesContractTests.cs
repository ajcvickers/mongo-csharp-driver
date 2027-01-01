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
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Configuration;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Operations;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders;
using MongoDB.Driver.Search;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver client facades and fluent APIs (Pass 1l):
    // annotations that encode a deliberate decision must be visible to consumers through reflection. These tests
    // never connect to a server (constructing settings or a ClusterKey does not connect) and do not register
    // anything in the global serializer registry.
    public class NullableRootFacadesContractTests
    {
        private static readonly NullabilityInfoContext s_context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            s_context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            s_context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                ?? type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(property);
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static, parameterTypes);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        private class CreateCollectionPoco
        {
            [BsonElement("a")]
            public int Value { get; set; }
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

        // The implementer's members must carry the interface's nullability (CS8766/CS8767 otherwise).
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
                }

                var interfaceParameters = interfaceMethod.GetParameters();
                var targetParameters = targetMethod.GetParameters();
                for (var j = 0; j < interfaceParameters.Length; j++)
                {
                    var type = interfaceParameters[j].ParameterType;
                    if (type.IsValueType || type.IsGenericParameter)
                    {
                        continue;
                    }

                    s_context.Create(targetParameters[j]).ReadState.Should().Be(s_context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                }
            }
        }

        // The compiler's nullable flag for one position of a member's type (0 oblivious, 1 not annotated, 2 annotated
        // with '?'), falling back to NullableContextAttribute on the member and its declaring types when the per-position
        // NullableAttribute was compressed away. Needed for unconstrained generic positions, where NullabilityInfoContext
        // reports Unknown or Nullable whether or not '?' was written (copied from Core/NullableCoreContractTests.cs).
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

        // The nullability of a where-clause constraint type is stored as a NullableAttribute on the GenericParamConstraint
        // metadata row, which System.Reflection does not expose (NullabilityInfoContext does not cover constraints), so it
        // is read with System.Reflection.Metadata. Returns the top-level flag: 1 = not annotated, 2 = annotated (nullable).
        // Copied from NullableRootDefinitionsContractTests.cs for the fluent constraints of later tasks.
        private static byte ConstraintNullableFlag(MethodInfo method, string typeParameterName)
        {
            using var peReader = new System.Reflection.PortableExecutable.PEReader(System.IO.File.OpenRead(method.Module.Assembly.Location));
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
            var definition = reader.GetMethodDefinition(System.Reflection.Metadata.Ecma335.MetadataTokens.MethodDefinitionHandle(method.MetadataToken));
            var typeParameter = definition.GetGenericParameters().Select(reader.GetGenericParameter).Single(p => reader.GetString(p.Name) == typeParameterName);
            var constraint = reader.GetGenericParameterConstraint(typeParameter.GetConstraints().Single());
            foreach (var attribute in constraint.GetCustomAttributes().Select(reader.GetCustomAttribute))
            {
                var attributeTypeName = attribute.Constructor.Kind == System.Reflection.Metadata.HandleKind.MethodDefinition
                    ? reader.GetString(reader.GetTypeDefinition(reader.GetMethodDefinition((System.Reflection.Metadata.MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()).Name)
                    : reader.GetMemberReference((System.Reflection.Metadata.MemberReferenceHandle)attribute.Constructor).Parent is var parent && parent.Kind == System.Reflection.Metadata.HandleKind.TypeReference
                        ? reader.GetString(reader.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)parent).Name)
                        : null;
                if (attributeTypeName != "NullableAttribute")
                {
                    continue;
                }

                var blob = reader.GetBlobReader(attribute.Value);
                blob.ReadUInt16(); // prolog
                if (blob.Length == 5)
                {
                    return blob.ReadByte(); // NullableAttribute(byte)
                }

                blob.ReadInt32(); // NullableAttribute(byte[]): the length, then the top-level flag first
                return blob.ReadByte();
            }

            // no NullableAttribute on the constraint: the nearest NullableContextAttribute applies
            for (MemberInfo scope = method; scope != null; scope = scope.DeclaringType)
            {
                var context = scope.CustomAttributes.SingleOrDefault(a => a.AttributeType.Name == "NullableContextAttribute");
                if (context != null)
                {
                    return (byte)context.ConstructorArguments[0].Value;
                }
            }

            return 0;
        }

        // ---- Task 1: client plumbing, leftover settings type and facade helpers ----

        [Fact]
        public void CompressorConfiguration_annotations()
        {
            var type = typeof(CompressorConfiguration);
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).ReadState.Should().Be(NullabilityState.Nullable);

            var properties = Property(type, nameof(CompressorConfiguration.Properties));
            properties.ReadState.Should().Be(NullabilityState.NotNull);
            properties.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, "keys");
            properties.GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.NotNull, "values (every product creator stores a non-null value, the zlib level is an int)");

            // the private equality helper tolerates null operands (ReferenceEquals checks)
            AssertParameters(Method(type, "IsEquivalentTo", typeof(IDictionary<string, object>), typeof(IDictionary<string, object>)), "x", "y");
        }

        [Fact]
        public void CompressorConfiguration_behavior()
        {
            var subject = new CompressorConfiguration(CompressorType.Zlib);

            subject.Equals(null).Should().BeFalse();
            subject.Properties.Should().NotBeNull().And.BeEmpty();
            subject.Properties["Level"] = 6;
            subject.Equals(new CompressorConfiguration(CompressorType.Zlib)).Should().BeFalse();
            MongoClientSettings.FromConnectionString("mongodb://localhost/?compressors=zlib&zlibCompressionLevel=6").Compressors[0].Properties["Level"].Should().Be(6);
        }

        private static readonly string[] s_clusterKeyNullable =
        [
            "ApplicationName", "ClusterConfigurator", "Credential", "CryptClientSettings", "LibraryInfo", "LoggingSettings",
            "ReplicaSetName", "ServerApi", "Socks5ProxySettings", "SrvAllowedHostsSuffix", "SslSettings", "TracingOptions"
        ];

        [Fact]
        public void ClusterKey_annotations_match_ToClusterKey()
        {
            var type = typeof(ClusterKey);
            var referenceProperties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => !p.PropertyType.IsValueType)
                .ToList();
            referenceProperties.Select(p => p.Name).Should().Contain(s_clusterKeyNullable);
            referenceProperties.Should().HaveCount(15, "12 nullable members plus Compressors, Servers and SrvServiceName");

            foreach (var property in referenceProperties)
            {
                var expected = s_clusterKeyNullable.Contains(property.Name) ? NullabilityState.Nullable : NullabilityState.NotNull;
                s_context.Create(property).ReadState.Should().Be(expected, $"ClusterKey.{property.Name}");

                // ToClusterKey fills each member from the same-named MongoClientSettings member (CryptClientSettings comes
                // from the nullable AutoEncryptionOptions)
                var settingsProperty = typeof(MongoClientSettings).GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance);
                if (settingsProperty != null)
                {
                    s_context.Create(settingsProperty).ReadState.Should().Be(expected, $"MongoClientSettings.{property.Name} feeds ClusterKey.{property.Name}");
                }
            }

            var constructor = type.GetConstructors().Single();
            AssertParameters(constructor, s_clusterKeyNullable.Select(n => char.ToLowerInvariant(n[0]) + n.Substring(1)).ToArray());

            Param(Method(type, nameof(object.Equals), typeof(object)), 0).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void ClusterKey_behavior()
        {
            var subject = new MongoClientSettings().ToClusterKey();

            subject.Credential.Should().BeNull();
            subject.ApplicationName.Should().BeNull();
            subject.ServerApi.Should().BeNull();
            subject.SslSettings.Should().BeNull();
            subject.CryptClientSettings.Should().BeNull();
            subject.Compressors.Should().NotBeNull().And.BeEmpty();
            subject.Servers.Should().NotBeNull().And.ContainSingle();
            subject.SrvServiceName.Should().Be("mongodb");
            subject.Equals(null).Should().BeFalse();
            subject.Equals(new MongoClientSettings().ToClusterKey()).Should().BeTrue();
        }

        [Fact]
        public void IInheritableMongoClientSettings_annotations_and_parity()
        {
            var type = typeof(IInheritableMongoClientSettings);
            Property(type, "ReadEncoding").ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, "WriteEncoding").ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, "ReadConcern").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "ReadPreference").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "WriteConcern").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "SerializationDomain").ReadState.Should().Be(NullabilityState.NotNull);

            // the only implementer (annotated in 1i) must match
            AssertInterfaceParity(typeof(MongoClientSettings), type);
        }

        [Fact]
        public void IClusterSource_annotations_and_parity()
        {
            var type = typeof(IClusterSource);
            var get = Method(type, "Get", typeof(ClusterKey));
            Return(get).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(get);
            AssertParameters(Method(type, "Return", typeof(IClusterInternal)));

            AssertInterfaceParity(typeof(DefaultClusterSource), type);
            AssertInterfaceParity(typeof(DisposingClusterSource), type);
            Property(typeof(DefaultClusterSource), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(DisposingClusterSource), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void ExtensionManager_annotations_and_parity()
        {
            var type = typeof(ExtensionManager);
            Property(type, nameof(ExtensionManager.SaslMechanisms)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ExtensionManager.KmsProviders)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ExtensionManager.AutoEncryptionProvider)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertInterfaceParity(type, typeof(IExtensionManager));

            var subject = new ExtensionManager();
            subject.SaslMechanisms.Should().NotBeNull();
            subject.KmsProviders.Should().NotBeNull();
            subject.AutoEncryptionProvider.Should().NotBeNull();
        }

        [Fact]
        public void IBulkWriteModelRenderer_parameters_are_non_null()
        {
            // the interface carries whole models (serialization context and model non-null); the optional model parts
            // (Collation?, Hint?, ArrayFilters?, Sort?) are read by the implementer from the 1j models
            var methods = typeof(IBulkWriteModelRenderer).GetMethods();
            methods.Should().HaveCount(6);
            foreach (var method in methods)
            {
                AssertParameters(method);
            }
        }

        [Fact]
        public void BsonSerializerExtensions_annotations()
        {
            var type = typeof(BsonSerializerExtensions);

            var getDocumentId = Methods(type, nameof(BsonSerializerExtensions.GetDocumentId)).Single();
            Return(getDocumentId).ReadState.Should().Be(NullabilityState.Nullable, "null when the serializer is not an IBsonIdProvider");
            AssertParameters(getDocumentId);
            NullableFlag(getDocumentId.GetParameters()[1], 0).Should().Be(1, "document stays a bare TDocument");

            var setDocumentIdIfMissing = Methods(type, nameof(BsonSerializerExtensions.SetDocumentIdIfMissing)).Single();
            Return(setDocumentIdIfMissing).ReadState.Should().Be(NullabilityState.Nullable, "null when the serializer is not an IBsonIdProvider");
            AssertParameters(setDocumentIdIfMissing, "container");
            NullableFlag(setDocumentIdIfMissing.GetParameters()[2], 0).Should().Be(1, "document stays a bare TDocument");
        }

        [Fact]
        public void BsonSerializerExtensions_behavior()
        {
            Int32Serializer.Instance.GetDocumentId(1).Should().BeNull();
            Int32Serializer.Instance.SetDocumentIdIfMissing(null, 1).Should().BeNull();

            var document = new BsonDocument("x", 1);
            BsonDocumentSerializer.Instance.GetDocumentId(document).Should().BeNull("the document has no _id yet");

            // ClientBulkWriteOpsSectionFormatter passes a null container
            var id = BsonDocumentSerializer.Instance.SetDocumentIdIfMissing(null, document);
            id.Should().BeOfType<BsonObjectId>();
            ((object)document["_id"]).Should().Be(id);
            BsonDocumentSerializer.Instance.GetDocumentId(document).Should().Be(id);

            // a null document (InsertOneModel does not guard it) still reaches the id provider (pass-through `!`)
            Record.Exception(() => BsonDocumentSerializer.Instance.GetDocumentId((BsonDocument)null)).Should().BeOfType<NullReferenceException>();
            Record.Exception(() => BsonDocumentSerializer.Instance.SetDocumentIdIfMissing(null, (BsonDocument)null)).Should().BeOfType<NullReferenceException>();
        }

        [Fact]
        public void AggregateHelper_annotations()
        {
            var type = typeof(AggregateHelper);

            var render = Methods(type, nameof(AggregateHelper.RenderAggregatePipeline)).Single();
            Return(render).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(render);

            var getOutCollection = Method(type, nameof(AggregateHelper.GetOutCollection), typeof(BsonDocument), typeof(DatabaseNamespace));
            Return(getOutCollection).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(getOutCollection);
        }

        [Fact]
        public void AggregateHelper_behavior()
        {
            var args = new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry);

            var rendered = AggregateHelper.RenderAggregatePipeline(new EmptyPipelineDefinition<BsonDocument>(), args, out var isAggregateToCollection);
            rendered.Documents.Should().BeEmpty();
            isAggregateToCollection.Should().BeFalse();

            AggregateHelper.RenderAggregatePipeline(PipelineDefinition<BsonDocument, BsonDocument>.Create(new[] { BsonDocument.Parse("{ $out : 'c' }") }), args, out isAggregateToCollection);
            isAggregateToCollection.Should().BeTrue();

            var defaultDatabase = new DatabaseNamespace("d");
            AggregateHelper.GetOutCollection(BsonDocument.Parse("{ $out : 'c' }"), defaultDatabase).FullName.Should().Be("d.c");
            AggregateHelper.GetOutCollection(BsonDocument.Parse("{ $merge : { into : { coll : 'c' } } }"), defaultDatabase).FullName.Should().Be("d.c");
        }

        [Fact]
        public void ChangeStreamHelper_annotations()
        {
            var type = typeof(ChangeStreamHelper);

            var overloads = Methods(type, nameof(ChangeStreamHelper.CreateChangeStreamOperation));
            overloads.Should().HaveCount(3);
            foreach (var overload in overloads)
            {
                Return(overload).ReadState.Should().Be(NullabilityState.NotNull);
                // options: the callers forward the public `ChangeStreamOptions options = null`, and SetOperationOptions does
                // `options ??= new ChangeStreamOptions()`; translationOptions: the callers pass the nullable
                // MongoClientSettings.TranslationOptions
                AssertParameters(overload, "options", "translationOptions");
            }

            AssertParameters(Methods(type, "RenderPipeline").Single(), "translationOptions");
            AssertParameters(Methods(type, "SetOperationOptions").Single(), "options");
        }

        [Fact]
        public void ChangeStreamHelper_behavior()
        {
            var pipeline = new EmptyPipelineDefinition<ChangeStreamDocument<BsonDocument>>();
            var readConcern = ReadConcern.Majority;

            var operation = ChangeStreamHelper.CreateChangeStreamOperation(
                pipeline,
                options: null,
                readConcern,
                new MessageEncoderSettings(),
                retryRequested: false,
                maxAdaptiveRetries: 0,
                enableOverloadRetargeting: false,
                translationOptions: null,
                BsonSerializer.DefaultSerializationDomain);

            operation.ReadConcern.Should().BeSameAs(readConcern);
            operation.ResumeAfter.Should().BeNull();
            operation.StartAfter.Should().BeNull();
            operation.StartAtOperationTime.Should().BeNull();
            operation.Collation.Should().BeNull();
            operation.Comment.Should().BeNull();
            operation.BatchSize.Should().NotHaveValue();
            operation.FullDocument.Should().Be(ChangeStreamFullDocumentOption.Default);
            operation.Pipeline.Should().BeEmpty();
            operation.ResultSerializer.Should().BeOfType<ChangeStreamDocumentSerializer<BsonDocument>>();
        }

        // ---- Task 2: session handle, transactions and operation executor ----

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(field);
        }

        [Fact]
        public void ClientSessionHandle_annotations_and_parity()
        {
            var type = typeof(ClientSessionHandle);

            // the single implementer of the 1i IClientSession/IClientSessionHandle must carry their nullability
            AssertInterfaceParity(type, typeof(IClientSession));
            AssertInterfaceParity(type, typeof(IClientSessionHandle));
            AssertInterfaceParity(type, typeof(IClientSessionInternal));

            // forwarded from the nullable 1g ICoreSession values
            Property(type, nameof(ClientSessionHandle.ClusterTime)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(ClientSessionHandle.OperationTime)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(ClientSessionHandle.SnapshotTime)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(ClientSessionHandle.Client)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ClientSessionHandle.Options)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ClientSessionHandle.ServerSession)).ReadState.Should().Be(NullabilityState.NotNull, "created lazily by the getter");
            Property(type, nameof(ClientSessionHandle.WrappedCoreSession)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(ClientSessionHandle.Fork))).ReadState.Should().Be(NullabilityState.NotNull);

            AssertParameters(Method(type, nameof(ClientSessionHandle.StartTransaction), typeof(TransactionOptions)), "transactionOptions");
            AssertParameters(Methods(type, nameof(ClientSessionHandle.WithTransaction)).Single(), "transactionOptions");
            AssertParameters(Methods(type, nameof(ClientSessionHandle.WithTransactionAsync)).Single(), "transactionOptions");
            Return(Methods(type, nameof(ClientSessionHandle.WithTransactionAsync)).Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Method(type, nameof(ClientSessionHandle.AdvanceClusterTime), typeof(BsonDocument)));
            AssertParameters(Method(type, nameof(ClientSessionHandle.AdvanceOperationTime), typeof(BsonTimestamp)));

            var getEffectiveTransactionOptions = Method(type, "GetEffectiveTransactionOptions", typeof(TransactionOptions));
            Return(getEffectiveTransactionOptions).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(getEffectiveTransactionOptions, "transactionOptions");

            // product creators (MongoClient.StartSession, OperationExecutor.StartImplicitSession, Fork) pass non-null values
            var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            constructors.Should().HaveCount(2);
            foreach (var constructor in constructors)
            {
                AssertParameters(constructor);
            }

            Field(type, "_serverSession").ReadState.Should().Be(NullabilityState.Nullable, "created lazily by the ServerSession getter");
            foreach (var name in new[] { "_client", "_clock", "_coreSession", "_options", "_random" })
            {
                Field(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
        }

        [Fact]
        public void IClientSessionInternal_options_are_nullable()
        {
            // the 1i IClientSessionExtensions callers pass AbortTransactionOptions?/CommitTransactionOptions?, and the
            // implementation forwards them to ICoreSessionExtensions, which treats null as "no options"
            var methods = typeof(IClientSessionInternal).GetMethods();
            methods.Should().HaveCount(4);
            foreach (var method in methods)
            {
                AssertParameters(method, "options");
            }
        }

        [Fact]
        public void ClientSessionHandle_behavior_forwards_null_core_values()
        {
            var mockCoreSession = new Mock<ICoreSessionHandle>();
            mockCoreSession.SetupGet(s => s.ClusterTime).Returns((BsonDocument)null);
            mockCoreSession.SetupGet(s => s.OperationTime).Returns((BsonTimestamp)null);
            mockCoreSession.SetupGet(s => s.SnapshotTime).Returns((BsonTimestamp)null);
            mockCoreSession.SetupGet(s => s.IsSnapshot).Returns(true);
            var client = Mock.Of<IMongoClient>(c => c.Settings == new MongoClientSettings());

            var subject = new ClientSessionHandle(client, new ClientSessionOptions(), mockCoreSession.Object);

            subject.ClusterTime.Should().BeNull();
            subject.OperationTime.Should().BeNull();
            subject.SnapshotTime.Should().BeNull();
            subject.GetSnapshotTime().Should().BeNull("a snapshot session before its first read");
        }

        [Fact]
        public void ClientSessionHandle_StartTransaction_with_null_options_forwards_effective_options()
        {
            var mockCoreSession = new Mock<ICoreSessionHandle>();
            var mockCoreSessionInternal = mockCoreSession.As<ICoreSessionInternal>();
            var client = Mock.Of<IMongoClient>(c => c.Settings == new MongoClientSettings());
            var options = new ClientSessionOptions { DefaultTransactionOptions = new TransactionOptions(readConcern: ReadConcern.Majority) };
            var subject = new ClientSessionHandle(client, options, mockCoreSession.Object);

            subject.StartTransaction(null);

            // null options fall back to the session defaults, then the client settings
            mockCoreSessionInternal.Verify(
                m => m.StartTransaction(
                    It.Is<TransactionOptions>(o => o != null && o.ReadConcern == ReadConcern.Majority && o.ReadPreference == ReadPreference.Primary && o.WriteConcern == WriteConcern.Acknowledged),
                    true),
                Times.Once);
        }

        private static ClientSessionHandle CreateClientSessionHandleOverCoreSession(out CoreServerSession coreServerSession)
        {
            // a real CoreSession over a mocked cluster: StartTransaction and AbortTransaction of an empty transaction do
            // not contact a server
            var mockCluster = new Mock<IClusterInternal>();
            mockCluster.SetupGet(c => c.Description).Returns(new ClusterDescription(new ClusterId(), false, null, ClusterType.LoadBalanced, null));
            var options = new ClientSessionOptions();
            coreServerSession = new CoreServerSession();
            var coreSession = new CoreSession(mockCluster.Object, coreServerSession, options.ToCore());
            var client = Mock.Of<IMongoClient>(c => c.Settings == new MongoClientSettings());
            return new ClientSessionHandle(client, options, new CoreSessionHandle(coreSession));
        }

        [Fact]
        public void ClientSessionHandle_WithTransaction_behavior()
        {
            using var subject = CreateClientSessionHandleOverCoreSession(out _);
            CoreTransaction transactionSeenByCallback = null;

            var result = subject.WithTransaction(
                (session, cancellationToken) =>
                {
                    // TransactionExecutor set CurrentTransaction.OperationContext right after StartTransaction
                    transactionSeenByCallback = session.WrappedCoreSession.CurrentTransaction;
                    transactionSeenByCallback.OperationContext.Should().NotBeNull();
                    session.AbortTransaction(cancellationToken);
                    return 1;
                },
                transactionOptions: null);

            result.Should().Be(1);
            transactionSeenByCallback.Should().NotBeNull();
            subject.WrappedCoreSession.CurrentTransaction.Should().BeSameAs(transactionSeenByCallback);
            transactionSeenByCallback.State.Should().Be(CoreTransactionState.Aborted, "the callback ended the transaction, so no commit is attempted");
        }

        [Fact]
        public async Task ClientSessionHandle_WithTransactionAsync_behavior()
        {
            using var subject = CreateClientSessionHandleOverCoreSession(out _);
            CoreTransaction transactionSeenByCallback = null;

            var result = await subject.WithTransactionAsync(
                async (session, cancellationToken) =>
                {
                    transactionSeenByCallback = session.WrappedCoreSession.CurrentTransaction;
                    transactionSeenByCallback.OperationContext.Should().NotBeNull();
                    await session.AbortTransactionAsync(cancellationToken);
                    return 2;
                });

            result.Should().Be(2);
            transactionSeenByCallback.Should().NotBeNull();
            transactionSeenByCallback.State.Should().Be(CoreTransactionState.Aborted);
        }

        [Fact]
        public void ServerSession_annotations_and_parity()
        {
            var type = typeof(ServerSession);
            AssertInterfaceParity(type, typeof(IServerSession));
            Property(type, nameof(ServerSession.Id)).ReadState.Should().Be(NullabilityState.NotNull, "a product client session always wraps a pooled CoreServerSession");
            AssertParameters(type.GetConstructors().Single());
        }

        [Fact]
        public void ServerSession_behavior()
        {
            var coreServerSession = new CoreServerSession();
            new ServerSession(coreServerSession).Id.Should().BeSameAs(coreServerSession.Id).And.NotBeNull();

            using var session = CreateClientSessionHandleOverCoreSession(out var wrappedCoreServerSession);
            session.ServerSession.Id.Should().BeSameAs(wrappedCoreServerSession.Id);
            session.ServerSession.Should().BeSameAs(session.ServerSession, "created once, lazily");
        }

        [Fact]
        public void TransactionExecutor_annotations()
        {
            var type = typeof(TransactionExecutor);

            var executeWithRetries = Methods(type, nameof(TransactionExecutor.ExecuteWithRetries)).Single();
            AssertParameters(executeWithRetries, "transactionOptions");
            var executeWithRetriesAsync = Methods(type, nameof(TransactionExecutor.ExecuteWithRetriesAsync)).Single();
            AssertParameters(executeWithRetriesAsync, "transactionOptions");
            Return(executeWithRetriesAsync).ReadState.Should().Be(NullabilityState.NotNull);

            // true is also returned with null options (no root-context timeout configured), so no [NotNullWhen(true)]
            var shouldAbortTransaction = Methods(type, "ShouldAbortTransaction").Single();
            AssertParameters(shouldAbortTransaction, "abortOptions");
            shouldAbortTransaction.GetParameters()[2].CustomAttributes.Should().NotContain(a => a.AttributeType.Name == "NotNullWhenAttribute");

            foreach (var name in new[] { "CommitWithRetries", "CommitWithRetriesAsync", "HasErrorLabel", "IsMaxTimeMSExpiredException", "IsTimedOut", "IsTransactionInStartingOrInProgressState", "ShouldRetryCommit", "ShouldRetryTransaction" })
            {
                AssertParameters(Methods(type, name).Single());
            }
        }

        [Fact]
        public void AbortTransactionOptions_and_CommitTransactionOptions_behavior()
        {
            new AbortTransactionOptions(null).Timeout.Should().NotHaveValue();
            new CommitTransactionOptions(null).Timeout.Should().NotHaveValue();
            new AbortTransactionOptions(TimeSpan.FromSeconds(1)).Timeout.Should().Be(TimeSpan.FromSeconds(1));
            new CommitTransactionOptions(Timeout.InfiniteTimeSpan).Timeout.Should().Be(Timeout.InfiniteTimeSpan);
        }

        [Fact]
        public void IOperationExecutor_annotations_and_parity()
        {
            var type = typeof(IOperationExecutor);
            var methods = type.GetMethods();
            methods.Should().HaveCount(5);
            foreach (var method in methods)
            {
                // operation context, operation and read preference are guarded by the implementation
                AssertParameters(method);
                if (method.ReturnType.IsGenericParameter)
                {
                    // NullabilityInfoContext reads an unconstrained type parameter as maybe-null (Nullable on every TFM)
                    // whether or not '?' was written, so the bare TResult is pinned through the compiler flag
                    // (1 = not annotated): a TResult? here would be a stricter-looking return nothing else would catch.
                    NullableFlag(method.ReturnParameter.CustomAttributes, method, 0).Should().Be(1, method.Name);
                }
                else
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
                    if (method.ReturnType.IsGenericType && method.ReturnType.GetGenericArguments()[0].IsGenericParameter)
                    {
                        NullableFlag(method.ReturnParameter.CustomAttributes, method, 1).Should().Be(1, method.Name); // Task<TResult>
                    }
                }
            }

            var implementer = typeof(OperationExecutor);
            AssertInterfaceParity(implementer, type);
            AssertParameters(implementer.GetConstructors().Single());
            Field(implementer, "_client").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "CreateReadBinding", "CreateReadWriteBinding" })
            {
                var method = Methods(implementer, name).Single();
                AssertParameters(method);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            }
        }

        [Fact]
        public void OperationExecutor_behavior()
        {
            var mockCluster = new Mock<IClusterInternal>();
            mockCluster.Setup(c => c.StartSession(It.IsAny<CoreSessionOptions>())).Returns(Mock.Of<ICoreSessionHandle>());
            var mockClient = new Mock<IMongoClient>();
            mockClient.SetupGet(c => c.Cluster).Returns(mockCluster.Object);
            mockClient.SetupGet(c => c.Settings).Returns(new MongoClientSettings());
            var subject = new OperationExecutor(mockClient.Object);

            var session = subject.StartImplicitSession();

            session.Should().NotBeNull();
            session.Options.Should().NotBeNull();
            session.Client.Should().BeSameAs(mockClient.Object);

            subject.Dispose();
            Record.Exception(() => subject.StartImplicitSession()).Should().BeOfType<ObjectDisposedException>();
        }

        // ---- Task 3: find fluent and index manager ----

        // The positions of a signature that are not NotNull (Nullable, or Unknown while the file is oblivious): the top
        // level, array elements and generic type arguments, recursively. Value types and bare type parameters are skipped
        // (an unconstrained type parameter always reads as maybe-null; those positions are pinned through NullableFlag).
        private static IEnumerable<string> NonNotNullPositions(NullabilityInfo info, string path)
        {
            if (info.Type.IsGenericParameter)
            {
                yield break;
            }

            if (!info.Type.IsValueType && info.ReadState != NullabilityState.NotNull)
            {
                yield return path;
            }

            if (info.ElementType != null)
            {
                foreach (var position in NonNotNullPositions(info.ElementType, path + "[]"))
                {
                    yield return position;
                }
            }

            for (var i = 0; i < info.GenericTypeArguments.Length; i++)
            {
                foreach (var position in NonNotNullPositions(info.GenericTypeArguments[i], $"{path}<{i}>"))
                {
                    yield return position;
                }
            }
        }

        private static string Signature(MethodInfo method) =>
            $"{method.Name}({string.Join(",", method.GetParameters().Select(p => p.ParameterType.Name))})";

        // Reflection sweep over the declared public methods (not accessors) and properties of a type: every position of every
        // parameter and return that is not a bare type parameter or a value type, returned when it is not NotNull. Keys are
        // "Signature parameterName<i>..." or "Signature return<i>..." and "Property" for properties.
        private static string[] SweepNonNotNullPositions(Type type)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var positions = new List<string>();
            foreach (var method in type.GetMethods(flags).Where(m => !m.IsSpecialName))
            {
                var signature = Signature(method);
                if (method.ReturnType != typeof(void))
                {
                    positions.AddRange(NonNotNullPositions(s_context.Create(method.ReturnParameter), signature + " return"));
                }

                foreach (var parameter in method.GetParameters())
                {
                    positions.AddRange(NonNotNullPositions(s_context.Create(parameter), $"{signature} {parameter.Name}"));
                }
            }

            foreach (var property in type.GetProperties(flags))
            {
                positions.AddRange(NonNotNullPositions(s_context.Create(property), property.Name));
            }

            return positions.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        }

        // A full nullability shape (top level, array elements and type arguments, recursively) for parity comparisons.
        private static string Shape(NullabilityInfo info) =>
            info.ReadState + "/" + info.WriteState
            + (info.ElementType != null ? "[" + Shape(info.ElementType) + "]" : "")
            + (info.GenericTypeArguments.Length > 0 ? "<" + string.Join(",", info.GenericTypeArguments.Select(Shape)) + ">" : "");

        // Interface-vs-base parity over the whole shape of every parameter and return (plus the raw compiler flag at a bare
        // type-parameter position, which NullabilityInfoContext reads as maybe-null either way); returns the mismatches.
        private static List<string> ShapeParityMismatches(Type implementer, Type @interface)
        {
            var mismatches = new List<string>();
            var map = implementer.GetInterfaceMap(@interface);
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var interfaceMethod = map.InterfaceMethods[i];
                var targetMethod = map.TargetMethods[i];
                var pairs = new List<(string Name, ParameterInfo Interface, ParameterInfo Target)> { ("return", interfaceMethod.ReturnParameter, targetMethod.ReturnParameter) };
                pairs.AddRange(interfaceMethod.GetParameters().Zip(targetMethod.GetParameters(), (a, b) => (a.Name, a, b)));
                foreach (var (name, interfaceParameter, targetParameter) in pairs)
                {
                    if (interfaceParameter.ParameterType == typeof(void))
                    {
                        continue;
                    }

                    var bare = interfaceParameter.ParameterType.IsGenericParameter;
                    var expected = Shape(s_context.Create(interfaceParameter)) + (bare ? " flag " + NullableFlag(interfaceParameter, 0) : "");
                    var actual = Shape(s_context.Create(targetParameter)) + (bare ? " flag " + NullableFlag(targetParameter, 0) : "");
                    if (expected != actual)
                    {
                        mismatches.Add($"{implementer.Name}.{Signature(targetMethod)} {name}: {actual} vs {@interface.Name} {expected}");
                    }
                }
            }

            return mismatches;
        }

        private static readonly string[] s_findFluentNullablePositions =
        {
            "As(IBsonSerializer`1) resultSerializer",
            "Project(ProjectionDefinition`2) projection",
            "Sort(SortDefinition`1) sort",
            "ToString(ExpressionTranslationOptions) translationOptions"
        };

        [Fact]
        public void IFindFluent_and_FindFluentBase_annotations()
        {
            SweepNonNotNullPositions(typeof(IFindFluent<,>)).Should().Equal(s_findFluentNullablePositions);
            SweepNonNotNullPositions(typeof(IOrderedFindFluent<,>)).Should().BeEmpty();
            typeof(IOrderedFindFluent<,>).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Should().BeEmpty();
            SweepNonNotNullPositions(typeof(FindFluentBase<,>)).Should().Equal(s_findFluentNullablePositions);

            Property(typeof(IFindFluent<,>), "Filter").WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(FindFluentBase<,>), "Filter").WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void FindFluentBase_matches_IFindFluent_and_IAsyncCursorSource()
        {
            var implementer = typeof(FindFluentBase<,>);
            var mismatches = new List<string>();
            foreach (var @interface in implementer.GetInterfaces())
            {
                mismatches.AddRange(ShapeParityMismatches(implementer, @interface));
            }

            implementer.GetInterfaces().Select(i => i.Name).Should().BeEquivalentTo("IOrderedFindFluent`2", "IFindFluent`2", "IAsyncCursorSource`1");
            mismatches.Should().BeEmpty();

            // the internal implementation overrides with the same shapes
            var findFluent = typeof(FindFluent<,>);
            foreach (var @interface in findFluent.GetInterfaces())
            {
                mismatches.AddRange(ShapeParityMismatches(findFluent, @interface));
            }

            mismatches.Should().BeEmpty();
        }

        [Fact]
        public void FindFluent_annotations()
        {
            var type = typeof(FindFluent<,>);
            var constructor = type.GetConstructors().Single();
            AssertParameters(constructor, "session");
            Field(type, "_session").ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { "_collection", "_filter", "_options" })
            {
                Field(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            AssertParameters(Methods(type, "Render").Single(), "translationOptions");
            Return(Methods(type, "CreateCountOptions").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "ToString", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void IFindFluentExtensions_annotations()
        {
            var type = typeof(IFindFluentExtensions);

            // the only non-NotNull positions are the result types of the four object? sort selectors (U1); every receiver,
            // projection and selector shell is NotNull (guarded)
            SweepNonNotNullPositions(type).Should().Equal(
                "SortBy(IFindFluent`2,Expression`1) field<0><1>",
                "SortByDescending(IFindFluent`2,Expression`1) field<0><1>",
                "ThenBy(IOrderedFindFluent`2,Expression`1) field<0><1>",
                "ThenByDescending(IOrderedFindFluent`2,Expression`1) field<0><1>");

            var objectSelectors = type.GetMethods()
                .SelectMany(m => m.GetParameters())
                .Where(p => p.ParameterType.IsGenericType && p.ParameterType.GetGenericTypeDefinition() == typeof(System.Linq.Expressions.Expression<>))
                .Where(p => p.ParameterType.GetGenericArguments()[0].GetGenericArguments().Last() == typeof(object))
                .ToList();
            objectSelectors.Should().HaveCount(4);
            objectSelectors.Should().OnlyContain(p => s_context.Create(p).GenericTypeArguments[0].GenericTypeArguments[1].ReadState == NullabilityState.Nullable);

            // *OrDefault results are TProjection? (1e; no document is a null result); First/Single keep a bare TProjection
            foreach (var name in new[] { "FirstOrDefault", "SingleOrDefault" })
            {
                var method = Methods(type, name).Single();
                NullableFlag(method.ReturnParameter.CustomAttributes, method, 0).Should().Be(2, name);
                var asyncMethod = Methods(type, name + "Async").Single();
                Return(asyncMethod).ReadState.Should().Be(NullabilityState.NotNull, name + "Async");
                NullableFlag(asyncMethod.ReturnParameter.CustomAttributes, asyncMethod, 1).Should().Be(2, name + "Async");
            }

            foreach (var name in new[] { "First", "Single" })
            {
                var method = Methods(type, name).Single();
                NullableFlag(method.ReturnParameter.CustomAttributes, method, 0).Should().Be(1, name);
                var asyncMethod = Methods(type, name + "Async").Single();
                NullableFlag(asyncMethod.ReturnParameter.CustomAttributes, asyncMethod, 1).Should().Be(1, name + "Async");
            }
        }

        [Fact]
        public void IMongoIndexManager_and_MongoIndexManagerBase_annotations()
        {
            foreach (var type in new[] { typeof(IMongoIndexManager<>), typeof(MongoIndexManagerBase<>) })
            {
                // every options parameter is nullable (= null, or forwarded as null by the shorter overloads); sessions,
                // models (shell and elements), names, properties and results are NotNull
                var expected = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .SelectMany(m => m.GetParameters().Where(p => p.Name == "options").Select(p => $"{Signature(m)} options"))
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToArray();
                expected.Should().HaveCount(20, type.Name);
                SweepNonNotNullPositions(type).Should().Equal(expected, type.Name);
            }

            var toCreateManyIndexesOptions = Methods(typeof(MongoIndexManagerBase<>), "ToCreateManyIndexesOptions").Single();
            AssertParameters(toCreateManyIndexesOptions, "options");
            Return(toCreateManyIndexesOptions).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void MongoIndexManagerBase_matches_IMongoIndexManager()
        {
            var implementer = typeof(MongoIndexManagerBase<>);
            var @interface = implementer.GetInterfaces().Single();
            @interface.Name.Should().Be("IMongoIndexManager`1");
            implementer.GetInterfaceMap(@interface).InterfaceMethods.Should().HaveCount(39);

            ShapeParityMismatches(implementer, @interface).Should().BeEmpty();
        }

        private static FindFluent<BsonDocument, BsonDocument> CreateFindFluent(out Mock<IMongoCollection<BsonDocument>> mockCollection, FindOptions<BsonDocument, BsonDocument> options = null)
        {
            mockCollection = new Mock<IMongoCollection<BsonDocument>>();
            mockCollection.SetupGet(c => c.DocumentSerializer).Returns(BsonDocumentSerializer.Instance);
            mockCollection.SetupGet(c => c.Settings).Returns(new MongoCollectionSettings());
            return new FindFluent<BsonDocument, BsonDocument>(session: null, mockCollection.Object, new BsonDocument("x", 1), options ?? new FindOptions<BsonDocument, BsonDocument>());
        }

        [Fact]
        public void FindFluent_Sort_null_clears_the_sort()
        {
            var subject = CreateFindFluent(out var mockCollection);

            subject.Sort(new BsonDocument("a", 1)).Should().BeSameAs(subject);
            subject.ToString().Should().Be("find({ \"x\" : 1 }).sort({ \"a\" : 1 })");
            subject.Sort(null).Should().BeSameAs(subject);

            subject.Options.Sort.Should().BeNull();
            subject.ToString().Should().Be("find({ \"x\" : 1 })");
            subject.ToCursor();
            mockCollection.Verify(c => c.FindSync<BsonDocument>(subject.Filter, It.Is<FindOptions<BsonDocument, BsonDocument>>(o => o.Sort == null), CancellationToken.None), Times.Once);
        }

        [Fact]
        public void FindFluent_ThenBy_after_the_sort_was_cleared_stores_a_null_sort_and_throws_at_render()
        {
            // the hybrid '!' in IFindFluentExtensions.ThenBy/ThenByDescending: an ordered find whose sort was cleared still
            // combines a null sort, which throws NullReferenceException when rendered (unchanged)
            var subject = CreateFindFluent(out _);
            var ordered = subject.SortBy(x => x["a"]);
            ordered.ToString().Should().Be("find({ \"x\" : 1 }).sort({ \"a\" : 1 })");
            ordered.ThenByDescending(x => x["b"]).ToString().Should().Be("find({ \"x\" : 1 }).sort({ \"a\" : 1, \"b\" : -1 })");

            ordered.Sort(null);
            ordered.ThenBy(x => x["c"]);

            ordered.Options.Sort.Should().NotBeNull();
            Record.Exception(() => ordered.ToString()).Should().BeOfType<NullReferenceException>();
        }

        [Fact]
        public void FindFluent_As_without_a_serializer_uses_the_registry_serializer()
        {
            IFindFluent<BsonDocument, BsonDocument> subject = CreateFindFluent(out _);

            var result = subject.As<BsonDocument>();

            var projection = result.Options.Projection.Should().BeOfType<ClientSideDeserializationProjectionDefinition<BsonDocument, BsonDocument>>().Subject;
            projection.ResultSerializer.Should().BeNull();
            var rendered = projection.Render(new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry));
            rendered.Document.Should().BeNull();
            rendered.ProjectionSerializer.Should().BeOfType<BsonDocumentSerializer>();
            result.ToString().Should().Be("find({ \"x\" : 1 })");
        }

        [Fact]
        public void FindFluent_Project_copies_every_option()
        {
            var options = new FindOptions<BsonDocument, BsonDocument>
            {
                AllowDiskUse = true,
                AllowPartialResults = true,
                BatchSize = 2,
                Collation = new Collation("en_US"),
                Comment = "c",
                CursorType = CursorType.Tailable,
                Hint = "h_1",
                Let = new BsonDocument("v", 1),
                Limit = 3,
                Max = new BsonDocument("m", 9),
                MaxAwaitTime = TimeSpan.FromSeconds(1),
                MaxTime = TimeSpan.FromSeconds(2),
                Min = new BsonDocument("m", 1),
                NoCursorTimeout = true,
                Projection = new BsonDocument("p", 1),
                ReturnKey = true,
                ShowRecordId = true,
                Skip = 4,
                Sort = new BsonDocument("s", 1),
                Timeout = TimeSpan.FromSeconds(3),
                TranslationOptions = new ExpressionTranslationOptions()
            };
            var subject = CreateFindFluent(out var mockCollection, options);
            var projection = new BsonDocumentProjectionDefinition<BsonDocument, BsonDocument>(new BsonDocument("q", 1));

            var result = subject.Project(projection);

            var properties = typeof(FindOptions<BsonDocument, BsonDocument>).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(p => p.Name != "Projection")
                .ToList();
            properties.Should().HaveCount(20);
            foreach (var property in properties)
            {
                property.GetValue(result.Options).Should().Be(property.GetValue(options), property.Name);
            }

            result.Options.Projection.Should().BeSameAs(projection);
            result.Filter.Should().BeSameAs(subject.Filter);
            result.ToCursor();
            mockCollection.Verify(c => c.FindSync<BsonDocument>(subject.Filter, It.Is<FindOptions<BsonDocument, BsonDocument>>(o => o.Projection == projection), CancellationToken.None), Times.Once);
        }

        [Fact]
        public void FindFluent_Project_with_a_null_projection_deserializes_client_side()
        {
            // the body tolerates a null projection: it is stored into the nullable FindOptions.Projection and the collection
            // falls back to client-side deserialization with the registry serializer, as As<TNewProjection>() does
            var subject = CreateFindFluent(out var mockCollection, new FindOptions<BsonDocument, BsonDocument> { Projection = new BsonDocument("p", 1) });

            var result = subject.Project<BsonDocument>(null);

            result.Options.Projection.Should().BeNull();
            result.ToString().Should().Be("find({ \"x\" : 1 })");
            result.ToString(translationOptions: null).Should().Be("find({ \"x\" : 1 })");
            result.ToCursor();
            mockCollection.Verify(c => c.FindSync<BsonDocument>(subject.Filter, It.Is<FindOptions<BsonDocument, BsonDocument>>(o => o.Projection == null), CancellationToken.None), Times.Once);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void IFindFluentExtensions_OrDefault_returns_null_when_there_is_no_result(bool async)
        {
            var mockCursor = new Mock<IAsyncCursor<BsonDocument>>();
            mockCursor.Setup(c => c.MoveNext(It.IsAny<CancellationToken>())).Returns(false);
            mockCursor.Setup(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
            var mockFind = new Mock<IFindFluent<BsonDocument, BsonDocument>>();
            mockFind.SetupGet(f => f.Options).Returns(new FindOptions<BsonDocument, BsonDocument>());
            mockFind.Setup(f => f.Limit(It.IsAny<int?>())).Returns(mockFind.Object);
            mockFind.Setup(f => f.ToCursor(It.IsAny<CancellationToken>())).Returns(mockCursor.Object);
            mockFind.Setup(f => f.ToCursorAsync(It.IsAny<CancellationToken>())).ReturnsAsync(mockCursor.Object);

            if (async)
            {
                mockFind.Object.FirstOrDefaultAsync().GetAwaiter().GetResult().Should().BeNull();
                mockFind.Object.SingleOrDefaultAsync().GetAwaiter().GetResult().Should().BeNull();
            }
            else
            {
                mockFind.Object.FirstOrDefault().Should().BeNull();
                mockFind.Object.SingleOrDefault().Should().BeNull();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MongoIndexManagerBase_CreateOne_with_null_options_forwards_empty_CreateManyIndexesOptions(bool async)
        {
            var mockManager = new Mock<MongoIndexManagerBase<BsonDocument>> { CallBase = true };
            CreateManyIndexesOptions captured = null;
            mockManager
                .Setup(m => m.CreateMany(It.IsAny<IEnumerable<CreateIndexModel<BsonDocument>>>(), It.IsAny<CreateManyIndexesOptions>(), It.IsAny<CancellationToken>()))
                .Callback((IEnumerable<CreateIndexModel<BsonDocument>> _, CreateManyIndexesOptions o, CancellationToken _) => captured = o)
                .Returns(new[] { "x_1" });
            mockManager
                .Setup(m => m.CreateManyAsync(It.IsAny<IEnumerable<CreateIndexModel<BsonDocument>>>(), It.IsAny<CreateManyIndexesOptions>(), It.IsAny<CancellationToken>()))
                .Callback((IEnumerable<CreateIndexModel<BsonDocument>> _, CreateManyIndexesOptions o, CancellationToken _) => captured = o)
                .ReturnsAsync(new[] { "x_1" });
            var model = new CreateIndexModel<BsonDocument>(new BsonDocument("x", 1));

            var result = async
                ? mockManager.Object.CreateOneAsync(model, options: null).GetAwaiter().GetResult()
                : mockManager.Object.CreateOne(model, options: null);

            result.Should().Be("x_1");
            captured.Should().NotBeNull();
            captured.CommitQuorum.Should().BeNull();
            captured.MaxTime.Should().NotHaveValue();
            captured.Timeout.Should().NotHaveValue();
            captured.Comment.Should().BeNull();
        }

        // ---- Task 4: aggregate fluent ----

        // The nullable positions of IAggregateFluent<TResult> and AggregateFluentBase<TResult> (identical): the optional or
        // null-tolerant stage parameters mirrored from PipelineStageDefinitionBuilder (row 130), the optional serializers of
        // As/OfType, the Merge options (coalesced by the implementation) and the Out time series options. Everything else
        // (stage definitions, filters, sorts, projections, target collections, collection names, properties, results) is NotNull.
        private static readonly string[] s_aggregateFluentNullablePositions =
        {
            "As(IBsonSerializer`1) newResultSerializer",
            "Bucket(AggregateExpressionDefinition`2,IEnumerable`1,AggregateBucketOptions`1) options",
            "Bucket(AggregateExpressionDefinition`2,IEnumerable`1,ProjectionDefinition`2,AggregateBucketOptions`1) options",
            "BucketAuto(AggregateExpressionDefinition`2,Int32,AggregateBucketAutoOptions) options",
            "BucketAuto(AggregateExpressionDefinition`2,Int32,ProjectionDefinition`2,AggregateBucketAutoOptions) options",
            "ChangeStream(ChangeStreamStageOptions) options",
            "Densify(FieldDefinition`1,DensifyRange,FieldDefinition`1[]) partitionByFields",
            "Densify(FieldDefinition`1,DensifyRange,IEnumerable`1) partitionByFields",
            "Facet(IEnumerable`1,AggregateFacetOptions`1) options",
            "GraphLookup(IMongoCollection`1,FieldDefinition`2,FieldDefinition`2,AggregateExpressionDefinition`2,FieldDefinition`2,FieldDefinition`2,AggregateGraphLookupOptions`3) depthField",
            "GraphLookup(IMongoCollection`1,FieldDefinition`2,FieldDefinition`2,AggregateExpressionDefinition`2,FieldDefinition`2,FieldDefinition`2,AggregateGraphLookupOptions`3) options",
            "Lookup(IMongoCollection`1,BsonDocument,PipelineDefinition`2,FieldDefinition`2,AggregateLookupOptions`2) let",
            "Lookup(IMongoCollection`1,BsonDocument,PipelineDefinition`2,FieldDefinition`2,AggregateLookupOptions`2) options",
            "Lookup(String,FieldDefinition`1,FieldDefinition`1,FieldDefinition`1,AggregateLookupOptions`2) options",
            "Merge(IMongoCollection`1,MergeStageOptions`1,CancellationToken) mergeOptions",
            "MergeAsync(IMongoCollection`1,MergeStageOptions`1,CancellationToken) mergeOptions",
            "OfType(IBsonSerializer`1) newResultSerializer",
            "Out(IMongoCollection`1,TimeSeriesOptions,CancellationToken) timeSeriesOptions",
            "Out(String,TimeSeriesOptions,CancellationToken) timeSeriesOptions",
            "OutAsync(IMongoCollection`1,TimeSeriesOptions,CancellationToken) timeSeriesOptions",
            "OutAsync(String,TimeSeriesOptions,CancellationToken) timeSeriesOptions",
            "Search(SearchDefinition`1,SearchHighlightOptions`1,String,SearchCountOptions,Boolean,Boolean) count",
            "Search(SearchDefinition`1,SearchHighlightOptions`1,String,SearchCountOptions,Boolean,Boolean) highlight",
            "Search(SearchDefinition`1,SearchHighlightOptions`1,String,SearchCountOptions,Boolean,Boolean) indexName",
            "Search(SearchDefinition`1,SearchOptions`1) searchOptions",
            "SearchMeta(SearchDefinition`1,String,SearchCountOptions) count",
            "SearchMeta(SearchDefinition`1,String,SearchCountOptions) indexName",
            "UnionWith(IMongoCollection`1,PipelineDefinition`2) withPipeline",
            "Unwind(FieldDefinition`1,AggregateUnwindOptions`1) options",
            "VectorSearch(FieldDefinition`1,QueryVector,Int32,VectorSearchOptions`1) options"
        };

        [Fact]
        public void IAggregateFluent_and_AggregateFluentBase_annotations()
        {
            var expected = s_aggregateFluentNullablePositions.OrderBy(p => p, StringComparer.Ordinal).ToArray();
            expected.Should().HaveCount(30);
            SweepNonNotNullPositions(typeof(IAggregateFluent<>)).Should().Equal(expected);
            SweepNonNotNullPositions(typeof(AggregateFluentBase<>)).Should().Equal(expected);

            // IOrderedAggregateFluent.ThenBy(newSort) is guarded by the implementation
            typeof(IOrderedAggregateFluent<>).GetMethods().Select(Signature).Should().Equal("ThenBy(SortDefinition`1)");
            SweepNonNotNullPositions(typeof(IOrderedAggregateFluent<>)).Should().BeEmpty();
        }

        // The where-clause constraints of the Lookup/GraphLookup overloads that constrain the as-field type mirror row 137
        // (where TAs : IEnumerable<TAsElement>? or IEnumerable<TFrom>?): interface and base agree (CS8633 otherwise) and a
        // nullable as member (List<Other>? Others) binds without CS8631/CS8621.
        [Fact]
        public void IAggregateFluent_Lookup_and_GraphLookup_TAs_constraints_are_nullable()
        {
            var constrained = new List<MethodInfo>();
            foreach (var (type, count) in new[] { (typeof(IAggregateFluent<>), 2), (typeof(AggregateFluentBase<>), 2), (typeof(AggregateFluent<,>), 2), (typeof(IAggregateFluentExtensions), 4) })
            {
                var overloads = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(m => m.IsGenericMethodDefinition && m.GetGenericArguments().Any(a => a.Name == "TAs"))
                    .ToList();
                overloads.Should().HaveCount(count, type.Name);
                constrained.AddRange(overloads);
            }

            foreach (var method in constrained)
            {
                var tAs = method.GetGenericArguments().Single(a => a.Name == "TAs");
                var constraint = tAs.GetGenericParameterConstraints().Single();
                constraint.GetGenericTypeDefinition().Should().Be(typeof(IEnumerable<>));
                constraint.GetGenericArguments().Single().Name.Should().BeOneOf("TAsElement", "TFrom");
                ConstraintNullableFlag(method, "TAs").Should().Be(2, $"{method.DeclaringType.Name}.{method} TAs constraint is nullable");
            }

            // the other constraints are unchanged: OfType's TNewResult : TResult carries the caller's nullability and the
            // GeoNear coordinates are non-null by construction (1h)
            ConstraintNullableFlag(Methods(typeof(IAggregateFluent<>), "OfType").Single(), "TNewResult").Should().Be(1);
            ConstraintNullableFlag(Methods(typeof(AggregateFluentBase<>), "OfType").Single(), "TNewResult").Should().Be(1);
            var geoNear = Methods(typeof(IAggregateFluentExtensions), "GeoNear").Single(m => m.GetGenericArguments().Length == 3);
            ConstraintNullableFlag(geoNear, "TCoordinates").Should().Be(1);
        }

        [Fact]
        public void AggregateFluentBase_and_implementations_match_IAggregateFluent()
        {
            var mismatches = new List<string>();
            var mapped = 0;
            foreach (var implementer in new[] { typeof(AggregateFluentBase<>), typeof(AggregateFluent<,>), typeof(CollectionAggregateFluent<,>), typeof(DatabaseAggregateFluent<>) })
            {
                implementer.GetInterfaces().Select(i => i.Name).Should().BeEquivalentTo("IOrderedAggregateFluent`1", "IAggregateFluent`1", "IAsyncCursorSource`1");
                foreach (var @interface in implementer.GetInterfaces())
                {
                    mismatches.AddRange(ShapeParityMismatches(implementer, @interface));
                    mapped += implementer == typeof(AggregateFluentBase<>) ? implementer.GetInterfaceMap(@interface).InterfaceMethods.Length : 0;
                }
            }

            mismatches.Should().BeEmpty();
            mapped.Should().Be(1 + 50 + 2); // IOrderedAggregateFluent.ThenBy + IAggregateFluent (47 methods, 3 getters) + ToCursor(Async)

            // the constraints of the interface methods and their base implementations agree (reflection does not show them)
            var map = typeof(AggregateFluentBase<>).GetInterfaceMap(typeof(AggregateFluentBase<>).GetInterfaces().Single(i => i.Name == "IAggregateFluent`1"));
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                foreach (var typeParameter in map.InterfaceMethods[i].IsGenericMethodDefinition ? map.InterfaceMethods[i].GetGenericArguments() : Type.EmptyTypes)
                {
                    if (typeParameter.GetGenericParameterConstraints().Length == 1)
                    {
                        ConstraintNullableFlag(map.TargetMethods[i], typeParameter.Name).Should().Be(ConstraintNullableFlag(map.InterfaceMethods[i], typeParameter.Name), $"{map.InterfaceMethods[i]} {typeParameter.Name}");
                    }
                }
            }
        }

        [Fact]
        public void AggregateFluent_annotations()
        {
            var type = typeof(AggregateFluent<,>);
            AssertParameters(type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(), "session");
            Field(type, "_session").ReadState.Should().Be(NullabilityState.Nullable);
            Field(type, "_pipeline").ReadState.Should().Be(NullabilityState.NotNull);
            Field(type, "_options").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Pipeline").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(type, "WithPipeline").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(type, "WithPipeline").Single());
            Return(Method(type, "ToString", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);

            // implicit sessions: the session-less IMongoCollectionExtensions/IMongoDatabaseExtensions.Aggregate pass null
            AssertParameters(typeof(CollectionAggregateFluent<,>).GetConstructors().Single(), "session");
            Field(typeof(CollectionAggregateFluent<,>), "_collection").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(DatabaseAggregateFluent<>).GetConstructors().Single(), "session");
            Field(typeof(DatabaseAggregateFluent<>), "_database").ReadState.Should().Be(NullabilityState.NotNull);
        }

        private static readonly string[] s_aggregateFluentExtensionsNullablePositions =
        {
            "Bucket(IAggregateFluent`1,Expression`1,IEnumerable`1,AggregateBucketOptions`1) options",
            "Bucket(IAggregateFluent`1,Expression`1,IEnumerable`1,Expression`1,AggregateBucketOptions`1) options",
            "BucketAuto(IAggregateFluent`1,Expression`1,Int32,AggregateBucketAutoOptions) options",
            "BucketAuto(IAggregateFluent`1,Expression`1,Int32,Expression`1,AggregateBucketAutoOptions) options",
            "Densify(IAggregateFluent`1,Expression`1,DensifyRange,Expression`1[]) field<0><1>",
            "Densify(IAggregateFluent`1,Expression`1,DensifyRange,Expression`1[]) partitionByFields",
            "Densify(IAggregateFluent`1,Expression`1,DensifyRange,Expression`1[]) partitionByFields[]<0><1>",
            "Densify(IAggregateFluent`1,Expression`1,DensifyRange,IEnumerable`1) field<0><1>",
            "Densify(IAggregateFluent`1,Expression`1,DensifyRange,IEnumerable`1) partitionByFields",
            "Densify(IAggregateFluent`1,Expression`1,DensifyRange,IEnumerable`1) partitionByFields<0><0><1>",
            "Documents(IAggregateFluent`1,AggregateExpressionDefinition`2,IBsonSerializer`1) documentSerializer",
            "Documents(IAggregateFluent`1,IEnumerable`1,IBsonSerializer`1) documentSerializer",
            "GeoNear(IAggregateFluent`1,Double[],GeoNearOptions`2) options",
            "GeoNear(IAggregateFluent`1,GeoJsonPoint`1,GeoNearOptions`2) options",
            "GraphLookup(IAggregateFluent`1,IMongoCollection`1,Expression`1,Expression`1,Expression`1,Expression`1,AggregateGraphLookupOptions`3) options",
            "GraphLookup(IAggregateFluent`1,IMongoCollection`1,Expression`1,Expression`1,Expression`1,Expression`1,Expression`1,AggregateGraphLookupOptions`3) options",
            "GraphLookup(IAggregateFluent`1,IMongoCollection`1,FieldDefinition`2,FieldDefinition`2,AggregateExpressionDefinition`2,FieldDefinition`2,AggregateGraphLookupOptions`3) options",
            "GraphLookup(IAggregateFluent`1,IMongoCollection`1,FieldDefinition`2,FieldDefinition`2,AggregateExpressionDefinition`2,FieldDefinition`2,FieldDefinition`2) depthField",
            "Lookup(IAggregateFluent`1,IMongoCollection`1,BsonDocument,PipelineDefinition`2,Expression`1,AggregateLookupOptions`2) let",
            "Lookup(IAggregateFluent`1,IMongoCollection`1,BsonDocument,PipelineDefinition`2,Expression`1,AggregateLookupOptions`2) options",
            "Lookup(IAggregateFluent`1,IMongoCollection`1,BsonDocument,PipelineDefinition`2,FieldDefinition`2) let",
            "Lookup(IAggregateFluent`1,IMongoCollection`1,Expression`1,Expression`1,Expression`1,AggregateLookupOptions`2) as<0><1>",
            "Lookup(IAggregateFluent`1,IMongoCollection`1,Expression`1,Expression`1,Expression`1,AggregateLookupOptions`2) foreignField<0><1>",
            "Lookup(IAggregateFluent`1,IMongoCollection`1,Expression`1,Expression`1,Expression`1,AggregateLookupOptions`2) localField<0><1>",
            "Lookup(IAggregateFluent`1,IMongoCollection`1,Expression`1,Expression`1,Expression`1,AggregateLookupOptions`2) options",
            "RankFusion(IAggregateFluent`1,Dictionary`2,Dictionary`2,RankFusionOptions`1) options",
            "RankFusion(IAggregateFluent`1,Dictionary`2,Dictionary`2,RankFusionOptions`1) weights",
            "RankFusion(IAggregateFluent`1,PipelineDefinition`2[],RankFusionOptions`1) options",
            "RankFusion(IAggregateFluent`1,ValueTuple`2[],RankFusionOptions`1) options",
            "ScoreFusion(IAggregateFluent`1,Dictionary`2,ScoreFusionNormalization,Dictionary`2,ScoreFusionOptions`1) options",
            "ScoreFusion(IAggregateFluent`1,Dictionary`2,ScoreFusionNormalization,Dictionary`2,ScoreFusionOptions`1) weights",
            "ScoreFusion(IAggregateFluent`1,PipelineDefinition`2[],ScoreFusionNormalization,ScoreFusionOptions`1) options",
            "ScoreFusion(IAggregateFluent`1,ValueTuple`2[],ScoreFusionNormalization,ScoreFusionOptions`1) options",
            "Search(IAggregateFluent`1,SearchDefinition`1,Expression`1,SearchOptions`1) returnScope<0><1>",
            "Search(IAggregateFluent`1,SearchDefinition`1,Expression`1,SearchOptions`1) searchOptions",
            "Search(IAggregateFluent`1,SearchDefinition`1,FieldDefinition`2,SearchOptions`1) searchOptions",
            "SearchMeta(IAggregateFluent`1,SearchDefinition`1,Expression`1,String,SearchCountOptions) count",
            "SearchMeta(IAggregateFluent`1,SearchDefinition`1,Expression`1,String,SearchCountOptions) indexName",
            "SearchMeta(IAggregateFluent`1,SearchDefinition`1,Expression`1,String,SearchCountOptions) returnScope<0><1>",
            "SearchMeta(IAggregateFluent`1,SearchDefinition`1,FieldDefinition`1,String,SearchCountOptions) count",
            "SearchMeta(IAggregateFluent`1,SearchDefinition`1,FieldDefinition`1,String,SearchCountOptions) indexName",
            "SortBy(IAggregateFluent`1,Expression`1) field<0><1>",
            "SortByDescending(IAggregateFluent`1,Expression`1) field<0><1>",
            "ThenBy(IOrderedAggregateFluent`1,Expression`1) field<0><1>",
            "ThenByDescending(IOrderedAggregateFluent`1,Expression`1) field<0><1>",
            "Unwind(IAggregateFluent`1,Expression`1) field<0><1>",
            "Unwind(IAggregateFluent`1,Expression`1,AggregateUnwindOptions`1) field<0><1>",
            "Unwind(IAggregateFluent`1,Expression`1,AggregateUnwindOptions`1) options",
            "VectorSearch(IAggregateFluent`1,Expression`1,QueryVector,Int32,VectorSearchOptions`1) field<0><1>",
            "VectorSearch(IAggregateFluent`1,Expression`1,QueryVector,Int32,VectorSearchOptions`1) options"
        };

        [Fact]
        public void IAggregateFluentExtensions_annotations()
        {
            var type = typeof(IAggregateFluentExtensions);
            type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Should().HaveCount(63); // the plan said 64; the file declares 63

            // every receiver, stage input, selector shell, collection, pipeline and the guarded FieldDefinition returnScope
            // of Search/SearchMeta are NotNull; the listed positions are the mirrored stage options (row 130) and the
            // selector results (U1/U2)
            SweepNonNotNullPositions(type).Should().Equal(s_aggregateFluentExtensionsNullablePositions.OrderBy(p => p, StringComparer.Ordinal));

            // U1: 15 object? selectors (Densify field x2 and the 2 partitionByFields element selectors, Lookup x3, SearchMeta
            // returnScope, SortBy/SortByDescending/ThenBy/ThenByDescending, Unwind x2, VectorSearch); U2: the Search returnScope
            static Type SelectorResult(Type expression) => expression.GetGenericArguments()[0].GetGenericArguments().Last();
            static bool IsSelector(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(System.Linq.Expressions.Expression<>);
            var parameters = type.GetMethods().SelectMany(m => m.GetParameters()).ToList();
            var objectSelectors = parameters.Where(p => IsSelector(p.ParameterType) && SelectorResult(p.ParameterType) == typeof(object)).ToList();
            objectSelectors.Should().HaveCount(13);
            objectSelectors.Should().OnlyContain(p => s_context.Create(p).GenericTypeArguments[0].GenericTypeArguments[1].ReadState == NullabilityState.Nullable);
            var elementSelectors = parameters
                .Where(p => p.Name == "partitionByFields")
                .Select(p => (Parameter: p, Element: p.ParameterType.IsArray ? p.ParameterType.GetElementType() : p.ParameterType.GetGenericArguments()[0]))
                .Where(x => IsSelector(x.Element) && SelectorResult(x.Element) == typeof(object))
                .ToList();
            elementSelectors.Should().HaveCount(2);
            foreach (var (parameter, _) in elementSelectors)
            {
                var info = s_context.Create(parameter);
                (info.ElementType ?? info.GenericTypeArguments[0]).GenericTypeArguments[0].GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable);
            }

            var enumerableSelectors = parameters.Where(p => IsSelector(p.ParameterType) && SelectorResult(p.ParameterType).IsGenericType && SelectorResult(p.ParameterType).GetGenericTypeDefinition() == typeof(IEnumerable<>)).ToList();
            enumerableSelectors.Select(p => $"{p.Member.Name}.{p.Name}").Should().Equal("Search.returnScope");
            s_context.Create(enumerableSelectors.Single()).GenericTypeArguments[0].GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable);

            // *OrDefault results are TResult? (1e; no document is a null result); First/Single keep a bare TResult
            foreach (var name in new[] { "FirstOrDefault", "SingleOrDefault" })
            {
                var method = Methods(type, name).Single();
                NullableFlag(method.ReturnParameter.CustomAttributes, method, 0).Should().Be(2, name);
                var asyncMethod = Methods(type, name + "Async").Single();
                Return(asyncMethod).ReadState.Should().Be(NullabilityState.NotNull, name + "Async");
                NullableFlag(asyncMethod.ReturnParameter.CustomAttributes, asyncMethod, 1).Should().Be(2, name + "Async");
            }

            foreach (var name in new[] { "First", "Single" })
            {
                var method = Methods(type, name).Single();
                NullableFlag(method.ReturnParameter.CustomAttributes, method, 0).Should().Be(1, name);
                var asyncMethod = Methods(type, name + "Async").Single();
                NullableFlag(asyncMethod.ReturnParameter.CustomAttributes, asyncMethod, 1).Should().Be(1, name + "Async");
            }
        }

        // Top-level and nested read states with bare type parameters masked as T (their state is Unknown/TFM-variable).
        private static string MaskedStates(NullabilityInfo info) =>
            (info.Type.IsGenericParameter ? "T" : info.ReadState.ToString()) +
            (info.ElementType != null ? "[" + MaskedStates(info.ElementType) + "]" : "") +
            (info.GenericTypeArguments.Length > 0 ? "<" + string.Join(",", info.GenericTypeArguments.Select(MaskedStates)) + ">" : "");

        private static string MaskedShape(Type type) =>
            type.IsGenericParameter ? "T" :
            type.IsArray ? MaskedShape(type.GetElementType()) + "[]" :
            type.IsGenericType ? $"{type.GetGenericTypeDefinition().Name}<{string.Join(",", type.GetGenericArguments().Select(MaskedShape))}>" :
            type.Name;

        // The fluent parameters whose name differs from the stage parameter they feed.
        private static readonly Dictionary<string, string> s_fluentToStageParameterNames = new()
        {
            ["collectionName"] = "outputCollection", // Out(string): the collection is resolved through Database.GetCollection
            ["foreignCollectionName"] = "foreignCollection", // Lookup(string): likewise
            ["id"] = "value", // SortByCount and the expression Group
            ["newResultSerializer"] = "outputSerializer" // OfType
        };

        // Each fluent stage method (IAggregateFluent and IAggregateFluentExtensions, receiver and CancellationToken skipped,
        // an Async suffix dropped) is matched with the PipelineStageDefinitionBuilder overload of the same name whose
        // parameter names cover the fluent ones (fewest extra parameters, then equal shapes). Each fluent parameter is compared
        // with the stage parameter of the same name: the full masked state when the shapes are equal, the top-level state
        // otherwise. Returns the differences and the fluent methods without a stage twin.
        private static (List<string> Differences, List<string> NoTwin, List<string> Pairs) FluentStageParity()
        {
            var stageMethods = typeof(PipelineStageDefinitionBuilder).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            var fluentMethods = typeof(IAggregateFluent<>).GetMethods()
                .Concat(typeof(IOrderedAggregateFluent<>).GetMethods())
                .Where(m => !m.IsSpecialName)
                .Select(m => (Method: m, Parameters: m.GetParameters()))
                .Concat(typeof(IAggregateFluentExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => (Method: m, Parameters: m.GetParameters().Skip(1).ToArray())))
                .ToList();

            var differences = new List<string>();
            var noTwin = new List<string>();
            var pairs = new List<string>();
            foreach (var (method, allParameters) in fluentMethods)
            {
                var parameters = allParameters.Where(p => p.ParameterType != typeof(CancellationToken)).ToArray();
                var stageName = method.Name.EndsWith("Async") ? method.Name.Substring(0, method.Name.Length - 5) : method.Name;
                var names = parameters.Select(p => s_fluentToStageParameterNames.TryGetValue(p.Name, out var n) ? n : p.Name).ToArray();
                var twin = stageMethods
                    .Where(s => s.Name == stageName && names.All(n => s.GetParameters().Any(sp => sp.Name == n)))
                    .OrderBy(s => s.GetParameters().Length - names.Length)
                    .ThenByDescending(s => parameters.Count(p => MaskedShape(p.ParameterType) == MaskedShape(s.GetParameters().Single(sp => sp.Name == names[Array.IndexOf(parameters, p)]).ParameterType)))
                    .FirstOrDefault();
                var signature = $"{method.DeclaringType.Name}.{Signature(method)}";
                if (twin == null)
                {
                    noTwin.Add(signature);
                    continue;
                }

                for (var i = 0; i < parameters.Length; i++)
                {
                    var stageParameter = twin.GetParameters().Single(sp => sp.Name == names[i]);
                    var sameShape = MaskedShape(parameters[i].ParameterType) == MaskedShape(stageParameter.ParameterType);
                    var fluentState = sameShape ? MaskedStates(s_context.Create(parameters[i])) : s_context.Create(parameters[i]).ReadState.ToString();
                    var stageState = sameShape ? MaskedStates(s_context.Create(stageParameter)) : s_context.Create(stageParameter).ReadState.ToString();
                    if (parameters[i].ParameterType.IsGenericParameter || parameters[i].ParameterType.IsValueType && !parameters[i].ParameterType.IsGenericType)
                    {
                        continue;
                    }

                    var line = $"{signature} {parameters[i].Name}: {fluentState} vs stage {stageParameter.Name} {stageState}";
                    pairs.Add(line);
                    if (fluentState != stageState)
                    {
                        differences.Add(line);
                    }
                }
            }

            return (differences, noTwin, pairs);
        }

        [Fact]
        public void IAggregateFluent_and_extensions_mirror_PipelineStageDefinitionBuilder()
        {
            var (differences, noTwin, pairs) = FluentStageParity();

            // deliberate differences: the Merge options are coalesced by AggregateFluent (mergeOptions ?? new
            // MergeStageOptions), while the stage requires them; the extensions guard returnScope (Ensure.IsNotNull, or the
            // guarded ExpressionFieldDefinition constructor), while the stage tolerates null (guard wins)
            differences.Should().BeEquivalentTo(
                "IAggregateFluent`1.Merge(IMongoCollection`1,MergeStageOptions`1,CancellationToken) mergeOptions: Nullable<T> vs stage mergeOptions NotNull<T>",
                "IAggregateFluent`1.MergeAsync(IMongoCollection`1,MergeStageOptions`1,CancellationToken) mergeOptions: Nullable<T> vs stage mergeOptions NotNull<T>",
                "IAggregateFluentExtensions.Search(IAggregateFluent`1,SearchDefinition`1,FieldDefinition`2,SearchOptions`1) returnScope: NotNull<T,NotNull<T>> vs stage returnScope Nullable<T,NotNull<T>>",
                "IAggregateFluentExtensions.Search(IAggregateFluent`1,SearchDefinition`1,Expression`1,SearchOptions`1) returnScope: NotNull vs stage returnScope Nullable",
                "IAggregateFluentExtensions.SearchMeta(IAggregateFluent`1,SearchDefinition`1,FieldDefinition`1,String,SearchCountOptions) returnScope: NotNull<T> vs stage returnScope Nullable<T>",
                "IAggregateFluentExtensions.SearchMeta(IAggregateFluent`1,SearchDefinition`1,Expression`1,String,SearchCountOptions) returnScope: NotNull vs stage returnScope Nullable");

            // fluent-only members (no stage of the same name): pipeline plumbing, execution and the sort helpers
            noTwin.Should().BeEquivalentTo(
                "IAggregateFluent`1.AppendStage(PipelineStageDefinition`2)",
                "IAggregateFluent`1.As(IBsonSerializer`1)",
                "IAggregateFluent`1.ToCollection(CancellationToken)",
                "IAggregateFluent`1.ToCollectionAsync(CancellationToken)",
                "IOrderedAggregateFluent`1.ThenBy(SortDefinition`1)",
                "IAggregateFluentExtensions.SortBy(IAggregateFluent`1,Expression`1)",
                "IAggregateFluentExtensions.SortByDescending(IAggregateFluent`1,Expression`1)",
                "IAggregateFluentExtensions.ThenBy(IOrderedAggregateFluent`1,Expression`1)",
                "IAggregateFluentExtensions.ThenByDescending(IOrderedAggregateFluent`1,Expression`1)",
                "IAggregateFluentExtensions.First(IAggregateFluent`1,CancellationToken)",
                "IAggregateFluentExtensions.FirstAsync(IAggregateFluent`1,CancellationToken)",
                "IAggregateFluentExtensions.FirstOrDefault(IAggregateFluent`1,CancellationToken)",
                "IAggregateFluentExtensions.FirstOrDefaultAsync(IAggregateFluent`1,CancellationToken)",
                "IAggregateFluentExtensions.Single(IAggregateFluent`1,CancellationToken)",
                "IAggregateFluentExtensions.SingleAsync(IAggregateFluent`1,CancellationToken)",
                "IAggregateFluentExtensions.SingleOrDefault(IAggregateFluent`1,CancellationToken)",
                "IAggregateFluentExtensions.SingleOrDefaultAsync(IAggregateFluent`1,CancellationToken)");

            pairs.Count.Should().BeGreaterThan(150);
        }

        private static CollectionAggregateFluent<TDocument, TDocument> CreateAggregateFluent<TDocument>(out Mock<IMongoCollection<TDocument>> mockCollection, IBsonSerializer<TDocument> documentSerializer)
        {
            var databaseNamespace = new DatabaseNamespace("db");
            var mockDatabase = new Mock<IMongoDatabase>();
            mockDatabase.SetupGet(d => d.DatabaseNamespace).Returns(databaseNamespace);
            mockDatabase
                .Setup(d => d.GetCollection<TDocument>(It.IsAny<string>(), It.IsAny<MongoCollectionSettings>()))
                .Returns((string name, MongoCollectionSettings _) =>
                {
                    var other = new Mock<IMongoCollection<TDocument>>();
                    other.SetupGet(c => c.Database).Returns(mockDatabase.Object);
                    other.SetupGet(c => c.CollectionNamespace).Returns(new CollectionNamespace(databaseNamespace, name));
                    other.SetupGet(c => c.DocumentSerializer).Returns(documentSerializer);
                    return other.Object;
                });
            mockCollection = new Mock<IMongoCollection<TDocument>>();
            mockCollection.SetupGet(c => c.Database).Returns(mockDatabase.Object);
            mockCollection.SetupGet(c => c.CollectionNamespace).Returns(new CollectionNamespace(databaseNamespace, "c"));
            mockCollection.SetupGet(c => c.DocumentSerializer).Returns(documentSerializer);
            mockCollection.SetupGet(c => c.Settings).Returns(new MongoCollectionSettings());
            return new CollectionAggregateFluent<TDocument, TDocument>(session: null, mockCollection.Object, new EmptyPipelineDefinition<TDocument>(), new AggregateOptions());
        }

        private static RenderedPipelineDefinition<TOutput> RenderPipeline<TOutput>(IAggregateFluent<TOutput> aggregate) =>
            aggregate.Should().BeAssignableTo<AggregateFluent<BsonDocument, TOutput>>().Subject.Pipeline
                .Render(new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry));

        [Fact]
        public void AggregateFluent_As_and_OfType_without_a_serializer_use_the_registry_serializer()
        {
            IAggregateFluent<BsonDocument> subject = CreateAggregateFluent(out _, BsonDocumentSerializer.Instance);

            var asResult = subject.Match(new BsonDocument("x", 1)).As<BsonDocument>();
            var asNull = subject.Match(new BsonDocument("x", 1)).As<BsonDocument>(null);

            ((AggregateFluent<BsonDocument, BsonDocument>)asResult).Pipeline.OutputSerializer.Should().BeNull();
            RenderPipeline(asResult).OutputSerializer.Should().BeOfType<BsonDocumentSerializer>();
            asResult.ToString().Should().Be("aggregate([{ \"$match\" : { \"x\" : 1 } }])");
            asNull.ToString().Should().Be(asResult.ToString());

            // OfType with a null serializer renders the discriminator match and deserializes with the registry serializer
            // (the AggregateFluentTests.C/D classes, which other tests in this assembly also look up through the registry)
            IAggregateFluent<AggregateFluentTests.C> typed = CreateAggregateFluent(out _, BsonSerializer.LookupSerializer<AggregateFluentTests.C>());
            var ofType = typed.OfType<AggregateFluentTests.D>();
            var ofTypeNull = typed.OfType<AggregateFluentTests.D>(newResultSerializer: null);

            ofType.ToString().Should().Be("aggregate([{ \"$match\" : { \"_t\" : \"D\" } }])");
            ofTypeNull.ToString().Should().Be(ofType.ToString());
            var rendered = ((AggregateFluent<AggregateFluentTests.C, AggregateFluentTests.D>)ofType).Pipeline.Render(new RenderArgs<AggregateFluentTests.C>(BsonSerializer.LookupSerializer<AggregateFluentTests.C>(), BsonSerializer.SerializerRegistry));
            rendered.OutputSerializer.Should().BeSameAs(BsonSerializer.LookupSerializer<AggregateFluentTests.D>());
        }

        [Fact]
        public void AggregateFluent_optional_stage_parameters_accept_null()
        {
            IAggregateFluent<BsonDocument> subject = CreateAggregateFluent(out _, BsonDocumentSerializer.Instance);
            var range = DensifyRange.Numeric(DensifyBounds.Full, 1);

            // Unwind without options (extension selector, interface FieldDefinition with options: null)
            subject.Unwind(x => x["Tags"]).ToString().Should().Be("aggregate([{ \"$unwind\" : \"$Tags\" }])");
            subject.Unwind<BsonDocument, BsonDocument>(x => x["Tags"], options: null).ToString().Should().Be("aggregate([{ \"$unwind\" : \"$Tags\" }])");
            subject.Unwind<BsonDocument>((FieldDefinition<BsonDocument>)"Tags", null).ToString().Should().Be("aggregate([{ \"$unwind\" : \"$Tags\" }])");

            // Lookup with null options (the string overload resolves the foreign collection through Database) and a null let
            var expectedLookup = "aggregate([{ \"$lookup\" : { \"from\" : \"other\", \"localField\" : \"a\", \"foreignField\" : \"b\", \"as\" : \"o\" } }])";
            subject.Lookup<BsonDocument, BsonDocument>("other", "a", "b", "o", options: null).ToString().Should().Be(expectedLookup);
            var other = subject.Database.GetCollection<BsonDocument>("other");
            subject.Lookup<BsonDocument, BsonDocument, BsonDocument>(other, x => x["a"], x => x["b"], x => x["o"], options: null).ToString().Should().Be(expectedLookup);
            var lookupPipeline = new EmptyPipelineDefinition<BsonDocument>().Match(new BsonDocument("y", 1));
            var expectedPipelineLookup = "aggregate([{ \"$lookup\" : { \"from\" : \"other\", \"pipeline\" : [{ \"$match\" : { \"y\" : 1 } }], \"as\" : \"o\" } }])";
            subject.Lookup<BsonDocument, BsonDocument, IEnumerable<BsonDocument>, BsonDocument>(other, let: null, lookupPipeline, "o", options: null).ToString().Should().Be(expectedPipelineLookup);
            IAggregateFluentExtensions.Lookup(subject, other, let: null, lookupPipeline, (FieldDefinition<BsonDocument, IEnumerable<BsonDocument>>)"o").ToString().Should().Be(expectedPipelineLookup);

            // Densify with a null partitionByFields shell omits the partition (all four shapes)
            var expectedDensify = "aggregate([{ \"$densify\" : { \"field\" : \"ts\", \"range\" : { \"step\" : 1, \"bounds\" : \"full\" } } }])";
            subject.Densify("ts", range, (IEnumerable<FieldDefinition<BsonDocument>>)null).ToString().Should().Be(expectedDensify);
            subject.Densify("ts", range, (FieldDefinition<BsonDocument>[])null).ToString().Should().Be(expectedDensify);
            subject.Densify(x => x["ts"], range, (IEnumerable<System.Linq.Expressions.Expression<Func<BsonDocument, object>>>)null).ToString().Should().Be(expectedDensify);
            subject.Densify(x => x["ts"], range, (System.Linq.Expressions.Expression<Func<BsonDocument, object>>[])null).ToString().Should().Be(expectedDensify);

            // Search(searchDefinition, SearchOptions searchOptions) has no default but tolerates null (the stage uses ??=)
            var exists = Builders<BsonDocument>.Search.Exists("a");
            var expectedSearch = "aggregate([{ \"$search\" : { \"exists\" : { \"path\" : \"a\" } } }])";
            subject.Search(exists, (SearchOptions<BsonDocument>)null).ToString().Should().Be(expectedSearch);
            subject.Search(exists, highlight: null, indexName: null, count: null).ToString().Should().Be(expectedSearch);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AggregateFluent_Out_with_null_time_series_options_and_Merge_with_null_options(bool async)
        {
            IAggregateFluent<BsonDocument> subject = CreateAggregateFluent(out var mockCollection, BsonDocumentSerializer.Instance);
            var pipelines = new List<PipelineDefinition<BsonDocument, BsonDocument>>();
            mockCollection
                .Setup(c => c.Aggregate(It.IsAny<PipelineDefinition<BsonDocument, BsonDocument>>(), It.IsAny<AggregateOptions>(), It.IsAny<CancellationToken>()))
                .Callback((PipelineDefinition<BsonDocument, BsonDocument> p, AggregateOptions _, CancellationToken _) => pipelines.Add(p));
            mockCollection
                .Setup(c => c.AggregateAsync(It.IsAny<PipelineDefinition<BsonDocument, BsonDocument>>(), It.IsAny<AggregateOptions>(), It.IsAny<CancellationToken>()))
                .Callback((PipelineDefinition<BsonDocument, BsonDocument> p, AggregateOptions _, CancellationToken _) => pipelines.Add(p))
                .ReturnsAsync(Mock.Of<IAsyncCursor<BsonDocument>>());
            var output = subject.Database.GetCollection<BsonDocument>("out");

            if (async)
            {
                subject.OutAsync("out", timeSeriesOptions: null).GetAwaiter().GetResult();
                subject.OutAsync(output, timeSeriesOptions: null).GetAwaiter().GetResult();
                subject.MergeAsync(output, mergeOptions: null).GetAwaiter().GetResult();
            }
            else
            {
                subject.Out("out", timeSeriesOptions: null);
                subject.Out(output, timeSeriesOptions: null);
                subject.Merge(output, mergeOptions: null);
            }

            var rendered = pipelines.Select(p => p.Render(new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry)).Documents.Single()).ToList();
            rendered.Should().Equal(
                BsonDocument.Parse("{ $out : { db : \"db\", coll : \"out\" } }"),
                BsonDocument.Parse("{ $out : { db : \"db\", coll : \"out\" } }"),
                BsonDocument.Parse("{ $merge : { into : { db : \"db\", coll : \"out\" } } }"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void IAggregateFluentExtensions_OrDefault_returns_null_when_there_is_no_result(bool async)
        {
            var mockCursor = new Mock<IAsyncCursor<BsonDocument>>();
            mockCursor.Setup(c => c.MoveNext(It.IsAny<CancellationToken>())).Returns(false);
            mockCursor.Setup(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
            var mockAggregate = new Mock<IAggregateFluent<BsonDocument>>();
            mockAggregate.Setup(a => a.Limit(It.IsAny<long>())).Returns(mockAggregate.Object);
            mockAggregate.Setup(a => a.ToCursor(It.IsAny<CancellationToken>())).Returns(mockCursor.Object);
            mockAggregate.Setup(a => a.ToCursorAsync(It.IsAny<CancellationToken>())).ReturnsAsync(mockCursor.Object);

            if (async)
            {
                mockAggregate.Object.FirstOrDefaultAsync().GetAwaiter().GetResult().Should().BeNull();
                mockAggregate.Object.SingleOrDefaultAsync().GetAwaiter().GetResult().Should().BeNull();
            }
            else
            {
                mockAggregate.Object.FirstOrDefault().Should().BeNull();
                mockAggregate.Object.SingleOrDefault().Should().BeNull();
            }
        }

        // ---- Task 5: collection contract, abstract base and filtered collections ----

        // The nullable positions of IMongoCollection<TDocument> and MongoCollectionBase<TDocument> (identical): every options
        // parameter, the 74 with "= null" and the 4 non-defaulted DeleteMany/DeleteOne(Async)(filter, DeleteOptions options),
        // which the shorter overloads call with null and the base coalesces (P3). Sessions, filters, updates, pipelines,
        // fields, map/reduce functions, write models (shell and elements), properties, factories and results are NotNull.
        private static string[] CollectionOptionsPositions(Type type) =>
            type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName)
                .SelectMany(m => m.GetParameters().Where(p => p.Name == "options").Select(p => $"{Signature(m)} options"))
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();

        // The flag of a FindOneAnd* result: TProjection (position 0) or the TProjection of Task<TProjection> (position 1).
        private static byte FindOneAndResultFlag(MethodInfo method) =>
            NullableFlag(method.ReturnParameter.CustomAttributes, method, method.Name.EndsWith("Async") ? 1 : 0);

        [Fact]
        public void IMongoCollection_and_MongoCollectionBase_annotations()
        {
            foreach (var type in new[] { typeof(IMongoCollection<>), typeof(MongoCollectionBase<>) })
            {
                var expected = CollectionOptionsPositions(type);
                expected.Should().HaveCount(78, type.Name);
                SweepNonNotNullPositions(type).Should().Equal(expected, type.Name);

                var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName).ToList();
                methods.Should().HaveCount(86, type.Name);
                type.GetProperties().Select(p => p.Name).Should().BeEquivalentTo("CollectionNamespace", "Database", "DocumentSerializer", "Indexes", "SearchIndexes", "Settings");

                // sessions are NotNull (P5): every implementation guards and a session-less overload exists
                var sessions = methods.SelectMany(m => m.GetParameters()).Where(p => p.ParameterType == typeof(IClientSessionHandle)).ToList();
                sessions.Should().HaveCount(38, type.Name);
                sessions.Should().OnlyContain(p => p.Name == "session" && s_context.Create(p).ReadState == NullabilityState.NotNull);

                // the 4 options parameters without a default are nullable too
                var nonDefaulted = methods.SelectMany(m => m.GetParameters()).Where(p => p.Name == "options" && !p.HasDefaultValue).ToList();
                nonDefaulted.Select(p => $"{p.Member.Name}({p.ParameterType.Name})").Should().BeEquivalentTo(
                    "DeleteMany(DeleteOptions)", "DeleteManyAsync(DeleteOptions)", "DeleteOne(DeleteOptions)", "DeleteOneAsync(DeleteOptions)");

                // FindOneAndDelete/Replace/Update(Async) return TProjection? and Task<TProjection?> (P1: no document matched)
                var findOneAnd = methods.Where(m => m.Name.StartsWith("FindOneAnd")).ToList();
                findOneAnd.Should().HaveCount(12, type.Name);
                foreach (var method in findOneAnd)
                {
                    FindOneAndResultFlag(method).Should().Be(2, $"{type.Name}.{Signature(method)}");
                    if (method.Name.EndsWith("Async"))
                    {
                        Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{Signature(method)}");
                    }
                }

                // caller-chosen generics stay bare: TDocument document/replacement and the InsertMany elements
                var bare = methods.SelectMany(m => m.GetParameters()).Where(p => p.ParameterType.IsGenericParameter).ToList();
                bare.Select(p => p.Name).Distinct().Should().BeEquivalentTo("document", "replacement");
                bare.Should().OnlyContain(p => NullableFlag(p, 0) == 1);
                methods.Where(m => m.Name.StartsWith("InsertMany")).Select(m => m.GetParameters().Single(p => p.Name == "documents"))
                    .Should().HaveCount(4).And.OnlyContain(p => NullableFlag(p, 1) == 1);

                // OfType<TDerivedDocument>() where TDerivedDocument : TDocument carries the caller's nullability, unchanged
                ConstraintNullableFlag(methods.Single(m => m.Name == "OfType"), "TDerivedDocument").Should().Be(1, type.Name);
            }
        }

        // An override must carry its base definition's nullability (CS8764/CS8765 otherwise); returns the mismatches. Bare
        // type parameters are masked (a constrained one reads Unknown through a derived type) and compared by raw flag.
        private static List<string> OverrideShapeMismatches(Type type)
        {
            var mismatches = new List<string>();
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var baseDefinition = method.GetBaseDefinition();
                if (baseDefinition == method)
                {
                    continue;
                }

                var pairs = new List<(string Name, ParameterInfo Base, ParameterInfo Override)> { ("return", baseDefinition.ReturnParameter, method.ReturnParameter) };
                pairs.AddRange(baseDefinition.GetParameters().Zip(method.GetParameters(), (a, b) => (a.Name, a, b)));
                foreach (var (name, baseParameter, overrideParameter) in pairs)
                {
                    if (baseParameter.ParameterType == typeof(void))
                    {
                        continue;
                    }

                    var bare = baseParameter.ParameterType.IsGenericParameter;
                    var expected = MaskedStates(s_context.Create(baseParameter)) + (bare ? " flag " + NullableFlag(baseParameter, 0) : "");
                    var actual = MaskedStates(s_context.Create(overrideParameter)) + (bare ? " flag " + NullableFlag(overrideParameter, 0) : "");
                    if (expected != actual)
                    {
                        mismatches.Add($"{type.Name}.{Signature(method)} {name}: {actual} vs {baseDefinition.DeclaringType.Name} {expected}");
                    }
                }
            }

            return mismatches;
        }

        [Fact]
        public void MongoCollectionBase_and_filtered_collections_match_IMongoCollection()
        {
            var mismatches = new List<string>();
            foreach (var implementer in new[] { typeof(MongoCollectionBase<>), typeof(FilteredMongoCollectionBase<>), typeof(OfTypeMongoCollection<,>) })
            {
                foreach (var @interface in implementer.GetInterfaces())
                {
                    var map = implementer.GetInterfaceMap(@interface);
                    if (implementer == typeof(OfTypeMongoCollection<,>))
                    {
                        // TDerivedDocument is constrained (: TRootDocument), so reflection reads its nested positions as
                        // Unknown where the interface reads Nullable: compare with bare type parameters masked, plus raw flags
                        for (var i = 0; i < map.InterfaceMethods.Length; i++)
                        {
                            var interfaceParameters = new[] { map.InterfaceMethods[i].ReturnParameter }.Concat(map.InterfaceMethods[i].GetParameters()).ToArray();
                            var targetParameters = new[] { map.TargetMethods[i].ReturnParameter }.Concat(map.TargetMethods[i].GetParameters()).ToArray();
                            for (var j = 0; j < interfaceParameters.Length; j++)
                            {
                                if (interfaceParameters[j].ParameterType == typeof(void))
                                {
                                    continue;
                                }

                                var bare = interfaceParameters[j].ParameterType.IsGenericParameter;
                                var expected = MaskedStates(s_context.Create(interfaceParameters[j])) + (bare ? " flag " + NullableFlag(interfaceParameters[j], 0) : "");
                                var actual = MaskedStates(s_context.Create(targetParameters[j])) + (bare ? " flag " + NullableFlag(targetParameters[j], 0) : "");
                                if (expected != actual)
                                {
                                    mismatches.Add($"{implementer.Name}.{Signature(map.TargetMethods[i])} {j}: {actual} vs {@interface.Name} {expected}");
                                }
                            }
                        }
                    }
                    else
                    {
                        mismatches.AddRange(ShapeParityMismatches(implementer, @interface));
                    }

                    // the shape comparison reads a nested bare TProjection as maybe-null either way: compare the raw flags
                    for (var i = 0; i < map.InterfaceMethods.Length; i++)
                    {
                        if (map.InterfaceMethods[i].Name.StartsWith("FindOneAnd") && FindOneAndResultFlag(map.TargetMethods[i]) != FindOneAndResultFlag(map.InterfaceMethods[i]))
                        {
                            mismatches.Add($"{implementer.Name}.{Signature(map.TargetMethods[i])} result flag");
                        }
                    }
                }
            }

            mismatches.Should().BeEmpty();
            var collectionInterface = typeof(MongoCollectionBase<>).GetInterfaces().Single();
            collectionInterface.Name.Should().Be("IMongoCollection`1");
            typeof(MongoCollectionBase<>).GetInterfaceMap(collectionInterface).InterfaceMethods.Should().HaveCount(86 + 6);
            typeof(FilteredMongoCollectionBase<>).GetInterfaces().Select(i => i.Name).Should().BeEquivalentTo("IMongoCollection`1", "IFilteredMongoCollection`1");

            // the overrides (including the protected AdjustUpdateDefinition) carry their base definitions' annotations
            OverrideShapeMismatches(typeof(FilteredMongoCollectionBase<>)).Should().BeEmpty();
            OverrideShapeMismatches(typeof(OfTypeMongoCollection<,>)).Should().BeEmpty();
            Methods(typeof(OfTypeMongoCollection<,>), "AdjustUpdateDefinition").Single().GetBaseDefinition().DeclaringType.Name.Should().Be("FilteredMongoCollectionBase`1");
            foreach (var method in typeof(FilteredMongoCollectionBase<>).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.StartsWith("FindOneAnd")))
            {
                FindOneAndResultFlag(method).Should().Be(2, Signature(method));
            }
        }

        [Fact]
        public void Filtered_collection_internals_annotations()
        {
            SweepNonNotNullPositions(typeof(IFilteredMongoCollection<>)).Should().BeEmpty();
            typeof(IFilteredMongoCollection<>).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => m.Name).Should().BeEquivalentTo("get_Filter", "Filter");
            Property(typeof(IFilteredMongoCollection<>), "Filter").ReadState.Should().Be(NullabilityState.NotNull);

            // FilteredMongoCollectionBase: the filter and the wrapped collection are NotNull (the only creator, OfTypeMongoCollection,
            // passes the rendered OfType filter and the derived collection); CombineFilters tolerates a null filter (MapReduce
            // passes the nullable MapReduceOptions.Filter) and returns NotNull for a NotNull filter
            var filtered = typeof(FilteredMongoCollectionBase<>);
            AssertParameters(filtered.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Single());
            Field(filtered, "_filter").ReadState.Should().Be(NullabilityState.NotNull);
            Field(filtered, "_wrappedCollection").ReadState.Should().Be(NullabilityState.NotNull);
            Property(filtered, "Filter").ReadState.Should().Be(NullabilityState.NotNull);
            Property(filtered, "WrappedCollection").ReadState.Should().Be(NullabilityState.NotNull);
            var combineFilters = Methods(filtered, "CombineFilters").Single();
            AssertParameters(combineFilters, "filter");
            Return(combineFilters).ReadState.Should().Be(NullabilityState.Nullable);
            combineFilters.ReturnParameter.CustomAttributes.Should().ContainSingle(a => a.AttributeType.Name == "NotNullIfNotNullAttribute" && (string)a.ConstructorArguments[0].Value == "filter");
            foreach (var name in new[] { "AdjustUpdateDefinition", "CombineModelFilters", "CreateFilteredPipeline" })
            {
                var method = Methods(filtered, name).Single();
                AssertParameters(method);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            AssertParameters(typeof(OfTypeMongoCollection<,>).GetConstructors().Single());
            Field(typeof(OfTypeMongoCollection<,>), "_rootDocumentCollection").ReadState.Should().Be(NullabilityState.NotNull);

            // MongoCollectionBase helpers: options are coalesced or tested for null; the insert helpers pass a null
            // BulkWriteOptions to their bulk write delegate when there are no options
            var helpers = typeof(MongoCollectionBase<>).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetParameters().Any(p => p.Name == "options"))
                .ToList();
            helpers.Select(m => m.Name).Should().BeEquivalentTo(
                "DeleteMany", "DeleteManyAsync", "DeleteOne", "DeleteOneAsync", "InsertOne", "InsertOneAsync", "InsertMany", "InsertManyAsync",
                "ReplaceOne", "ReplaceOneAsync", "UpdateMany", "UpdateManyAsync", "UpdateOne", "UpdateOneAsync");
            foreach (var helper in helpers)
            {
                AssertParameters(helper, "options");
                var bulkWrite = helper.GetParameters().Last();
                var bulkWriteOptions = s_context.Create(bulkWrite).GenericTypeArguments[1].ReadState;
                bulkWriteOptions.Should().Be(helper.Name.StartsWith("Insert") ? NullabilityState.Nullable : NullabilityState.NotNull, $"{helper.Name} {bulkWrite.Name}");
            }
        }

        [Fact]
        public void OfTypeSerializer_annotations_match_the_Bson_interfaces()
        {
            var type = typeof(OfTypeSerializer<,>);
            AssertParameters(type.GetConstructors().Single());
            AssertParameters(Method(type, "Equals", typeof(object)), "obj");

            // IBsonIdProvider.GetDocumentId(object, out object? id, [NotNullWhen(true)] out Type? idNominalType,
            // out IIdGenerator? idGenerator) and SetDocumentId(object, object id); IBsonDocumentSerializer
            // .TryGetMemberSerializationInfo(string, [NotNullWhen(true)] out BsonSerializationInfo?)
            var getDocumentId = Methods(type, "GetDocumentId").Single();
            AssertParameters(getDocumentId, "id", "idNominalType", "idGenerator");
            AssertParameters(Methods(type, "SetDocumentId").Single());
            var tryGetMemberSerializationInfo = Methods(type, "TryGetMemberSerializationInfo").Single();
            AssertParameters(tryGetMemberSerializationInfo, "serializationInfo");

            static string[] NotNullWhen(MethodInfo method) => method.GetParameters()
                .Where(p => p.CustomAttributes.Any(a => a.AttributeType.Name == "NotNullWhenAttribute" && (bool)a.ConstructorArguments[0].Value))
                .Select(p => p.Name)
                .ToArray();
            NotNullWhen(getDocumentId).Should().Equal("idNominalType");
            NotNullWhen(tryGetMemberSerializationInfo).Should().Equal("serializationInfo");

            foreach (var @interface in new[] { typeof(IBsonIdProvider), typeof(IBsonDocumentSerializer) })
            {
                ShapeParityMismatches(type, @interface).Should().BeEmpty(@interface.Name);
                var map = type.GetInterfaceMap(@interface);
                for (var i = 0; i < map.InterfaceMethods.Length; i++)
                {
                    NotNullWhen(map.TargetMethods[i]).Should().Equal(NotNullWhen(map.InterfaceMethods[i]), map.InterfaceMethods[i].Name);
                }
            }
        }

        [Fact]
        public void OfTypeSerializer_member_and_id_lookups_return_false_and_null_when_absent()
        {
            // a derived serializer that is neither an IBsonDocumentSerializer nor an IBsonIdProvider
            var opaque = new OfTypeSerializer<OfTypeMongoCollectionTests.A, OfTypeMongoCollectionTests.B>(Mock.Of<IBsonSerializer<OfTypeMongoCollectionTests.B>>());
            opaque.TryGetMemberSerializationInfo("PropB", out var opaqueInfo).Should().BeFalse();
            opaqueInfo.Should().BeNull();
            opaque.GetDocumentId(new OfTypeMongoCollectionTests.B(), out var opaqueId, out var opaqueIdNominalType, out var opaqueIdGenerator).Should().BeFalse();
            opaqueId.Should().BeNull();
            opaqueIdNominalType.Should().BeNull();
            opaqueIdGenerator.Should().BeNull();
            opaque.SetDocumentId(new OfTypeMongoCollectionTests.B(), 1); // ignored

            // the class map serializer: an unknown member and a class without an id member
            var classMap = new OfTypeSerializer<OfTypeMongoCollectionTests.A, OfTypeMongoCollectionTests.B>(BsonSerializer.LookupSerializer<OfTypeMongoCollectionTests.B>());
            classMap.TryGetMemberSerializationInfo("Unknown", out var unknownInfo).Should().BeFalse();
            unknownInfo.Should().BeNull();
            classMap.TryGetMemberSerializationInfo("PropB", out var propBInfo).Should().BeTrue();
            propBInfo.ElementName.Should().Be("PropB");
            classMap.GetDocumentId(new OfTypeMongoCollectionTests.B(), out var noId, out var noIdNominalType, out var noIdGenerator).Should().BeFalse();
            noId.Should().BeNull();
            noIdNominalType.Should().BeNull();
            noIdGenerator.Should().BeNull();

            // BsonDocumentSerializer: a document without an _id reports true with a null id (so id is not [NotNullWhen(true)])
            var document = new OfTypeSerializer<BsonDocument, BsonDocument>(BsonDocumentSerializer.Instance);
            document.GetDocumentId(new BsonDocument("x", 1), out var id, out var idNominalType, out var idGenerator).Should().BeTrue();
            id.Should().BeNull();
            idNominalType.Should().Be(typeof(BsonValue));
            idGenerator.Should().BeSameAs(MongoDB.Bson.Serialization.IdGenerators.BsonObjectIdGenerator.Instance);
        }

        [Fact]
        public void OfType_collection_Filter_renders_the_discriminator_filter()
        {
            var databaseSettings = new MongoDatabaseSettings();
            databaseSettings.ApplyDefaultValues(new MongoClientSettings());
            IMongoDatabase database = new MongoDatabase(Mock.Of<IMongoClient>(c => c.Settings == new MongoClientSettings()), new DatabaseNamespace("foo"), databaseSettings, Mock.Of<IClusterInternal>(), new MockOperationExecutor());
            var collection = database.GetCollection<OfTypeMongoCollectionTests.A>("bar");

            static BsonDocument Render<TDocument>(IFilteredMongoCollection<TDocument> filtered) =>
                filtered.Filter.Render(new RenderArgs<TDocument>(filtered.DocumentSerializer, BsonSerializer.SerializerRegistry));

            // the expected filter is the OfType filter builder's rendering ({ _t : "B" }, or { _t : { $in : ["B", "C"] } } once
            // another test has registered the class map of the subclass C), so the test does not depend on test order
            static BsonDocument OfTypeFilter<TDerived>() where TDerived : OfTypeMongoCollectionTests.A =>
                Builders<OfTypeMongoCollectionTests.A>.Filter.OfType<TDerived>().Render(new RenderArgs<OfTypeMongoCollectionTests.A>(BsonSerializer.LookupSerializer<OfTypeMongoCollectionTests.A>(), BsonSerializer.SerializerRegistry));

            var ofType = collection.OfType<OfTypeMongoCollectionTests.B>();
            var rendered = Render(ofType);
            rendered.Should().Be(OfTypeFilter<OfTypeMongoCollectionTests.B>());
            rendered.Names.Should().Equal("_t");
            ofType.Should().BeOfType<OfTypeMongoCollection<OfTypeMongoCollectionTests.A, OfTypeMongoCollectionTests.B>>();
            ofType.CollectionNamespace.FullName.Should().Be("foo.bar");

            // With* keep the filter; OfType on a filtered collection starts again from the root collection
            var withReadPreference = (IFilteredMongoCollection<OfTypeMongoCollectionTests.B>)ofType.WithReadPreference(ReadPreference.Secondary);
            withReadPreference.Filter.Should().BeSameAs(ofType.Filter);
            withReadPreference.Settings.ReadPreference.Should().Be(ReadPreference.Secondary);
            Render(ofType.OfType<OfTypeMongoCollectionTests.C>()).Should().Be(OfTypeFilter<OfTypeMongoCollectionTests.C>());
        }

        private static (Mock<IMongoCollection<TDerived>> MockDerived, OfTypeMongoCollection<TRoot, TDerived> Subject) CreateOfTypeCollection<TRoot, TDerived>(BsonDocument filter)
            where TDerived : TRoot
        {
            var mockRoot = new Mock<IMongoCollection<TRoot>>();
            mockRoot.SetupGet(c => c.DocumentSerializer).Returns(BsonSerializer.LookupSerializer<TRoot>());
            var mockDerived = new Mock<IMongoCollection<TDerived>>();
            mockDerived.SetupGet(c => c.DocumentSerializer).Returns(BsonSerializer.LookupSerializer<TDerived>());
            return (mockDerived, new OfTypeMongoCollection<TRoot, TDerived>(mockRoot.Object, mockDerived.Object, filter));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Filtered_collection_FindOneAnd_returns_null_when_no_document_matched(bool async)
        {
            // P1: the wrapped collection returns null (the server replied value: null) and the filtered collection passes it on
            var (mockDerived, subject) = CreateOfTypeCollection<OfTypeMongoCollectionTests.A, OfTypeMongoCollectionTests.B>(new BsonDocument("_t", "B"));
            FilterDefinition<OfTypeMongoCollectionTests.B> filter = "{ PropB : 1 }";
            UpdateDefinition<OfTypeMongoCollectionTests.B> update = "{ $set : { PropB : 2 } }";
            var replacement = new OfTypeMongoCollectionTests.B();
            if (async)
            {
                mockDerived.Setup(c => c.FindOneAndDeleteAsync(It.IsAny<FilterDefinition<OfTypeMongoCollectionTests.B>>(), It.IsAny<FindOneAndDeleteOptions<OfTypeMongoCollectionTests.B, OfTypeMongoCollectionTests.B>>(), It.IsAny<CancellationToken>())).ReturnsAsync((OfTypeMongoCollectionTests.B)null);
                mockDerived.Setup(c => c.FindOneAndReplaceAsync(It.IsAny<FilterDefinition<OfTypeMongoCollectionTests.B>>(), replacement, It.IsAny<FindOneAndReplaceOptions<OfTypeMongoCollectionTests.B, OfTypeMongoCollectionTests.B>>(), It.IsAny<CancellationToken>())).ReturnsAsync((OfTypeMongoCollectionTests.B)null);
                mockDerived.Setup(c => c.FindOneAndUpdateAsync(It.IsAny<FilterDefinition<OfTypeMongoCollectionTests.B>>(), It.IsAny<UpdateDefinition<OfTypeMongoCollectionTests.B>>(), It.IsAny<FindOneAndUpdateOptions<OfTypeMongoCollectionTests.B, OfTypeMongoCollectionTests.B>>(), It.IsAny<CancellationToken>())).ReturnsAsync((OfTypeMongoCollectionTests.B)null);

                subject.FindOneAndDeleteAsync(filter).GetAwaiter().GetResult().Should().BeNull();
                subject.FindOneAndReplaceAsync(filter, replacement).GetAwaiter().GetResult().Should().BeNull();
                subject.FindOneAndUpdateAsync(filter, update).GetAwaiter().GetResult().Should().BeNull();
            }
            else
            {
                subject.FindOneAndDelete(filter).Should().BeNull();
                subject.FindOneAndReplace(filter, replacement).Should().BeNull();
                subject.FindOneAndUpdate(filter, update).Should().BeNull();
            }
        }

        [Fact]
        public void OfType_collection_upsert_with_a_null_discriminator_keeps_the_pre_existing_behavior()
        {
            // OfType<A>() on an IMongoCollection<A> whose class map does not require a discriminator: GetDiscriminator returns
            // null. A regular update gets $setOnInsert { _t : null }, which throws BsonSerializationException when rendered; a
            // pipeline update throws ArgumentNullException (BsonArray.Add) before anything is sent.
            var (mockDerived, subject) = CreateOfTypeCollection<OfTypeMongoCollectionTests.A, OfTypeMongoCollectionTests.A>(new BsonDocument("_t", "A"));
            var updates = new List<UpdateDefinition<OfTypeMongoCollectionTests.A>>();
            mockDerived
                .Setup(c => c.BulkWrite(It.IsAny<IEnumerable<WriteModel<OfTypeMongoCollectionTests.A>>>(), It.IsAny<BulkWriteOptions>(), It.IsAny<CancellationToken>()))
                .Callback((IEnumerable<WriteModel<OfTypeMongoCollectionTests.A>> requests, BulkWriteOptions _, CancellationToken _) => updates.Add(((UpdateOneModel<OfTypeMongoCollectionTests.A>)requests.Single()).Update))
                .Returns(new BulkWriteResult<OfTypeMongoCollectionTests.A>.Acknowledged(1, 0, 0, 0, 0, new List<WriteModel<OfTypeMongoCollectionTests.A>>(), new List<BulkWriteUpsert>()));

            subject.UpdateOne("{ }", "{ $set : { PropA : 1 } }", new UpdateOptions<OfTypeMongoCollectionTests.A> { IsUpsert = true });

            var serializer = BsonSerializer.LookupSerializer<OfTypeMongoCollectionTests.A>();
            var rendering = Record.Exception(() => updates.Single().Render(new RenderArgs<OfTypeMongoCollectionTests.A>(serializer, BsonSerializer.SerializerRegistry)));
            rendering.Should().BeOfType<BsonSerializationException>().Which.Message.Should().Contain("null values of type 'BsonValue'");

            var pipeline = new EmptyPipelineDefinition<OfTypeMongoCollectionTests.A>().AppendStage<OfTypeMongoCollectionTests.A, OfTypeMongoCollectionTests.A, OfTypeMongoCollectionTests.A>("{ $set : { PropA : 1 } }");
            var exception = Record.Exception(() => subject.UpdateOne("{ }", new PipelineUpdateDefinition<OfTypeMongoCollectionTests.A>(pipeline), new UpdateOptions<OfTypeMongoCollectionTests.A> { IsUpsert = true }));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
        }

        // ---- Task 6: collection implementation ----

        private static Type IndexManagerType => typeof(MongoCollectionImpl<>).GetNestedType("MongoIndexManager", BindingFlags.NonPublic);

        private static Type SearchIndexManagerType => typeof(MongoCollectionImpl<>).GetNestedType("MongoSearchIndexManager", BindingFlags.Public | BindingFlags.NonPublic);

        // Like SweepNonNotNullPositions, over the declared methods of the given visibility (compiler-generated helpers
        // excluded): every top-level and nested position that is not NotNull, for the explicit allow-lists below.
        private static string[] SweepDeclaredNonNotNullPositions(Type type, BindingFlags visibility)
        {
            var positions = new List<string>();
            foreach (var method in type.GetMethods(visibility | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName && !m.Name.StartsWith("<")))
            {
                var signature = Signature(method);
                if (method.ReturnType != typeof(void))
                {
                    positions.AddRange(NonNotNullPositions(s_context.Create(method.ReturnParameter), signature + " return"));
                }

                foreach (var parameter in method.GetParameters())
                {
                    positions.AddRange(NonNotNullPositions(s_context.Create(parameter), $"{signature} {parameter.Name}"));
                }
            }

            return positions.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        }

        // A MongoCollectionImpl created the way MongoClient creates one (MongoDatabase.GetCollection applies the database
        // defaults), over MockOperationExecutor: operations are captured, never sent.
        private static IMongoCollection<TDocument> CreateCollectionImpl<TDocument>(out MockOperationExecutor executor)
        {
            executor = new MockOperationExecutor { Client = Mock.Of<IMongoClient>(c => c.Settings == new MongoClientSettings()) };
            var databaseSettings = new MongoDatabaseSettings();
            databaseSettings.ApplyDefaultValues(executor.Client.Settings);
            IMongoDatabase database = new MongoDatabase(executor.Client, new DatabaseNamespace("foo"), databaseSettings, Mock.Of<IClusterInternal>(), executor);
            var collection = database.GetCollection<TDocument>("bar");
            collection.Should().BeOfType<MongoCollectionImpl<TDocument>>();
            return collection;
        }

        private static TValue DeserializeReply<TValue>(IBsonSerializer<TValue> serializer, string json)
        {
            using var reader = new MongoDB.Bson.IO.BsonDocumentReader(BsonDocument.Parse(json));
            return serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
        }

        [Fact]
        public void MongoCollectionImpl_overrides_match_MongoCollectionBase_and_IMongoCollection()
        {
            var type = typeof(MongoCollectionImpl<>);

            // every override carries its MongoCollectionBase definition's nullability (CS8764/CS8765 otherwise): options ?,
            // sessions and definitions NotNull, the FindOneAnd* results TProjection?/Task<TProjection?> (P1)
            var overrides = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.GetBaseDefinition() != m).ToList();
            overrides.Where(m => !m.IsSpecialName).Should().HaveCount(54);
            OverrideShapeMismatches(type).Should().BeEmpty();
            ShapeParityMismatches(type, type.GetInterfaces().Single(i => i.Name == "IMongoCollection`1")).Should().BeEmpty();

            var findOneAnd = overrides.Where(m => m.Name.StartsWith("FindOneAnd")).ToList();
            findOneAnd.Should().HaveCount(12);
            findOneAnd.Should().OnlyContain(m => FindOneAndResultFlag(m) == 2);
            overrides.SelectMany(m => m.GetParameters()).Where(p => p.ParameterType == typeof(IClientSessionHandle))
                .Should().HaveCount(24).And.OnlyContain(p => s_context.Create(p).ReadState == NullabilityState.NotNull);
            overrides.SelectMany(m => m.GetParameters()).Where(p => p.Name == "options")
                .Should().HaveCount(50).And.OnlyContain(p => s_context.Create(p).ReadState == NullabilityState.Nullable);

            // the non-generic IMongoCollection.DocumentSerializer (explicit) and the properties are NotNull
            foreach (var name in new[] { "CollectionNamespace", "Database", "DocumentSerializer", "Indexes", "SearchIndexes", "Settings" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            Property(type, "MongoDB.Driver.IMongoCollection.DocumentSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "_cluster", "_collectionNamespace", "_database", "_messageEncoderSettings", "_operationExecutor", "_documentSerializer", "_settings" })
            {
                Field(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            // P4: the [DisallowNull] X? settings are read in place (one commented '!' where a non-null value is required),
            // not through new private accessors
            type.GetProperties(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(p => p.Name).Should().NotContain(new[] { "ReadConcern", "ReadPreference", "WriteConcern" });
        }

        [Fact]
        public void MongoCollectionImpl_private_helpers_annotations()
        {
            var type = typeof(MongoCollectionImpl<>);
            foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                AssertParameters(constructor);
            }

            // the helpers that coalesce, test or forward a null options object take X? options; the ones whose callers
            // coalesce first (aggregate, map-reduce, FindOneAndUpdate) take NotNull options; explicitReadPreference is null
            // for the 4-argument overloads; RenderArrayFilters is null-in/null-out (the 1j ArrayFilters is nullable); the
            // operation name is the Pass 2e string? IReadOperation/IWriteOperation.OperationName
            SweepDeclaredNonNotNullPositions(type, BindingFlags.NonPublic).Should().Equal(
                "CreateBulkWriteOperation(IClientSessionHandle,IReadOnlyList`1,BulkWriteOptions) options",
                "CreateChangeStreamOperation(PipelineDefinition`2,ChangeStreamOptions) options",
                "CreateCountDocumentsOperation(FilterDefinition`1,CountOptions) options",
                "CreateDistinctManyOperation(FieldDefinition`2,FilterDefinition`1,DistinctOptions) options",
                "CreateDistinctOperation(FieldDefinition`2,FilterDefinition`1,DistinctOptions) options",
                "CreateEstimatedDocumentCountOperation(EstimatedDocumentCountOptions) options",
                "CreateFindOneAndDeleteOperation(FilterDefinition`1,FindOneAndDeleteOptions`2) options",
                "CreateFindOneAndReplaceOperation(FilterDefinition`1,Object,FindOneAndReplaceOptions`2) options",
                "CreateFindOperation(FilterDefinition`1,FindOptions`2) options",
                "CreateOperationContext(IClientSessionHandle,Nullable`1,String,CancellationToken) operationName",
                "ExecuteReadOperation(IClientSessionHandle,IReadOperation`1,ReadPreference,Nullable`1,CancellationToken) explicitReadPreference",
                "ExecuteReadOperationAsync(IClientSessionHandle,IReadOperation`1,ReadPreference,Nullable`1,CancellationToken) explicitReadPreference",
                "GetRenderArgs(ExpressionTranslationOptions) translationOptions",
                "RenderArrayFilters(IEnumerable`1) arrayFilters",
                "RenderArrayFilters(IEnumerable`1) return",
                "ResolveResultSerializer(IBsonSerializer`1) resultSerializer");

            // the nested index manager: its private operation factories take the nullable options of the public overloads
            AssertParameters(IndexManagerType.GetConstructors().Single());
            SweepDeclaredNonNotNullPositions(IndexManagerType, BindingFlags.NonPublic).Should().Equal(
                "CreateCreateIndexesOperation(IEnumerable`1,CreateManyIndexesOptions) options",
                "CreateDropAllOperation(DropIndexOptions) options",
                "CreateDropOneOperation(String,DropIndexOptions) options",
                "CreateListIndexesOperation(ListIndexesOptions) options");
            Field(IndexManagerType, "_collection").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void MongoCollectionImpl_index_managers_annotations()
        {
            // MongoIndexManager overrides MongoIndexManagerBase identically: its 16 options parameters are nullable (it inherits
            // the 4 CreateOne(Async) overloads with options, so 16 of the base's 20)
            OverrideShapeMismatches(IndexManagerType).Should().BeEmpty();
            var options = IndexManagerType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetParameters()).Where(p => p.Name == "options").ToList();
            options.Should().HaveCount(16).And.OnlyContain(p => s_context.Create(p).ReadState == NullabilityState.Nullable);
            SweepDeclaredNonNotNullPositions(IndexManagerType, BindingFlags.Public).Should().Equal(options.Select(p => $"{Signature((MethodInfo)p.Member)} options").OrderBy(p => p, StringComparer.Ordinal));

            // MongoSearchIndexManager implements the still-oblivious IMongoSearchIndexManager (1m): a null name is the
            // server's default index name (CreateSearchIndexModel.Name, row 87) and a null indexName lists every index
            var search = SearchIndexManagerType;
            AssertParameters(search.GetConstructors().Single());
            SweepDeclaredNonNotNullPositions(search, BindingFlags.Public | BindingFlags.NonPublic).Should().Equal(
                "CreateListIndexesStage(String) indexName",
                "CreateOne(BsonDocument,String,CancellationToken) name",
                "CreateOneAsync(BsonDocument,String,CancellationToken) name",
                "List(String,AggregateOptions,CancellationToken) aggregateOptions",
                "List(String,AggregateOptions,CancellationToken) indexName",
                "ListAsync(String,AggregateOptions,CancellationToken) aggregateOptions",
                "ListAsync(String,AggregateOptions,CancellationToken) indexName");
            search.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => m.Name).Distinct().Should().BeEquivalentTo(
                "CreateMany", "CreateManyAsync", "CreateOne", "CreateOneAsync", "DropOne", "DropOneAsync", "List", "ListAsync", "Update", "UpdateAsync");
        }

        [Fact]
        public void FindAndModifyValueDeserializer_returns_default_when_the_reply_value_is_null_or_missing()
        {
            // the P1 evidence: findAndModify replies { value : null } when no document matched (or for ReturnDocument.Before
            // on an upsert that inserted), and the value deserializer then returns default
            var documentDeserializer = new FindAndModifyValueDeserializer<BsonDocument>(BsonDocumentSerializer.Instance);
            DeserializeReply(documentDeserializer, "{ ok : 1, value : null }").Should().BeNull();
            DeserializeReply(documentDeserializer, "{ ok : 1 }").Should().BeNull();
            DeserializeReply(documentDeserializer, "{ ok : 1, value : { _id : 1 } }").Should().Be(new BsonDocument("_id", 1));
            DeserializeReply(new FindAndModifyValueDeserializer<int>(Int32Serializer.Instance), "{ ok : 1, value : null }").Should().Be(0);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MongoCollectionImpl_FindOneAnd_deserializes_the_reply_value_and_returns_null_when_no_document_matched(bool async)
        {
            var collection = CreateCollectionImpl<BsonDocument>(out var executor);
            FilterDefinition<BsonDocument> filter = "{ x : 1 }";
            var replacement = new BsonDocument("x", 2);
            UpdateDefinition<BsonDocument> update = "{ $set : { x : 2 } }";

            var results = async
                ? new[]
                {
                    collection.FindOneAndDeleteAsync(filter).GetAwaiter().GetResult(),
                    collection.FindOneAndReplaceAsync(filter, replacement).GetAwaiter().GetResult(),
                    collection.FindOneAndUpdateAsync(filter, update).GetAwaiter().GetResult()
                }
                : new[]
                {
                    collection.FindOneAndDelete(filter),
                    collection.FindOneAndReplace(filter, replacement),
                    collection.FindOneAndUpdate(filter, update)
                };

            // the executor replies with default (no document); each operation reads the reply's value through the
            // FindAndModifyValueDeserializer, which turns { value : null } into null, and sends no projection
            results.Should().OnlyContain(r => r == null);
            for (var i = 0; i < 3; i++)
            {
                var operation = (FindAndModifyOperationBase<BsonDocument>)executor.GetWriteCall<BsonDocument>().Operation;
                operation.ResultSerializer.Should().BeOfType<FindAndModifyValueDeserializer<BsonDocument>>();
                DeserializeReply(operation.ResultSerializer, "{ ok : 1, value : null }").Should().BeNull();
                DeserializeReply(operation.ResultSerializer, "{ ok : 1, value : { _id : 1 } }").Should().Be(new BsonDocument("_id", 1));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MongoCollectionImpl_Find_with_a_null_projection_deserializes_client_side(bool async)
        {
            // CreateFindOperation substitutes ClientSideDeserializationProjectionDefinition for a null FindOptions.Projection
            // (what IFindFluent.Project(null) stores): no projection is sent and the registry serializer reads the documents
            var collection = CreateCollectionImpl<OfTypeMongoCollectionTests.B>(out var executor);
            var find = collection.Find("{ PropB : 1 }").Project<OfTypeMongoCollectionTests.A>("{ PropA : 1 }").Project<OfTypeMongoCollectionTests.A>(null);
            find.Options.Projection.Should().BeNull();

            _ = async ? find.ToCursorAsync().GetAwaiter().GetResult() : find.ToCursor();

            var operation = (FindOperation<OfTypeMongoCollectionTests.A>)executor.GetReadCall<IAsyncCursor<OfTypeMongoCollectionTests.A>>().Operation;
            operation.Projection.Should().BeNull();
            operation.ResultSerializer.Should().BeSameAs(BsonSerializer.LookupSerializer<OfTypeMongoCollectionTests.A>());
            operation.Filter.Should().Be(new BsonDocument("PropB", 1));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MongoCollectionImpl_SearchIndexes_with_a_null_name_use_the_server_default(bool async)
        {
            var collection = CreateCollectionImpl<BsonDocument>(out var executor);
            executor.EnqueueResult(BsonDocument.Parse("{ indexesCreated : [ { id : '1', name : 'default' } ] }"));
            var definition = new BsonDocument("mappings", new BsonDocument("dynamic", true));

            var name = async ? collection.SearchIndexes.CreateOneAsync(definition, name: null).GetAwaiter().GetResult() : collection.SearchIndexes.CreateOne(definition, name: null);

            name.Should().Be("default");
            var operation = (CreateSearchIndexesOperation)executor.GetWriteCall<BsonDocument>().Operation;
            var request = ((IEnumerable<CreateSearchIndexRequest>)typeof(CreateSearchIndexesOperation).GetField("_requests", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(operation)).Single();
            request.Name.Should().BeNull();
            request.CreateIndexDocument().Should().Be(new BsonDocument("definition", definition));

            // a null index name lists every search index, with the default read concern
            _ = async ? collection.SearchIndexes.ListAsync(null).GetAwaiter().GetResult() : collection.SearchIndexes.List(null);
            var aggregate = (AggregateOperation<BsonDocument>)executor.GetReadCall<IAsyncCursor<BsonDocument>>().Operation;
            aggregate.Pipeline.Should().Equal(BsonDocument.Parse("{ $listSearchIndexes : { } }"));
            aggregate.ReadConcern.Should().Be(ReadConcern.Default);
        }

        [Fact]
        public void MongoCollectionImpl_settings_concerns_are_non_null_and_With_methods_keep_them_non_null()
        {
            // the invariant behind the settings '!': MongoDatabase.GetCollection applies the database defaults before the
            // collection is created, and With* clone the frozen settings and replace one value through a guarded setter
            var collection = CreateCollectionImpl<BsonDocument>(out var executor);
            void AssertConcerns(IMongoCollection<BsonDocument> c, ReadConcern readConcern, ReadPreference readPreference, WriteConcern writeConcern)
            {
                c.Should().BeOfType<MongoCollectionImpl<BsonDocument>>();
                c.Settings.IsFrozen.Should().BeTrue();
                c.Settings.ReadConcern.Should().Be(readConcern);
                c.Settings.ReadPreference.Should().Be(readPreference);
                c.Settings.WriteConcern.Should().Be(writeConcern);
            }

            AssertConcerns(collection, ReadConcern.Default, ReadPreference.Primary, WriteConcern.Acknowledged);
            AssertConcerns(collection.WithReadConcern(ReadConcern.Majority), ReadConcern.Majority, ReadPreference.Primary, WriteConcern.Acknowledged);
            AssertConcerns(collection.WithReadPreference(ReadPreference.Secondary), ReadConcern.Default, ReadPreference.Secondary, WriteConcern.Acknowledged);
            AssertConcerns(collection.WithWriteConcern(WriteConcern.WMajority), ReadConcern.Default, ReadPreference.Primary, WriteConcern.WMajority);
            Record.Exception(() => collection.WithReadConcern(null)).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => collection.WithReadPreference(null)).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => collection.WithWriteConcern(null)).Should().BeOfType<ArgumentNullException>();

            // the change stream factory receives the settings' read concern (the one site that needs a non-null value)
            collection.WithReadConcern(ReadConcern.Majority).Watch();
            var changeStream = (ChangeStreamOperation<ChangeStreamDocument<BsonDocument>>)executor.GetReadCall<IChangeStreamCursor<ChangeStreamDocument<BsonDocument>>>().Operation;
            changeStream.ReadConcern.Should().Be(ReadConcern.Majority);

            // the exception of the hybrid '!': a settings subclass whose Clone override drops the values is defaulted by
            // GetCollection, but With* then create a collection with a null read concern, which the change stream operation
            // rejects (ArgumentNullException from its guarded setter), as before
            var dropping = collection.Database.GetCollection<BsonDocument>("baz", new ValueDroppingCollectionSettings());
            dropping.Settings.ReadConcern.Should().Be(ReadConcern.Default);
            var withReadPreference = dropping.WithReadPreference(ReadPreference.Secondary);
            withReadPreference.Settings.ReadConcern.Should().BeNull();
            Record.Exception(() => withReadPreference.Watch()).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
        }

        private sealed class ValueDroppingCollectionSettings : MongoCollectionSettings
        {
            public override MongoCollectionSettings Clone() => new ValueDroppingCollectionSettings();
        }

        [Fact]
        public void MongoCollectionImpl_BulkWrite_converts_models_with_CorrelationId_set_to_the_index_and_null_ArrayFilters()
        {
            // MongoBulkWriteException.FromCore relies on CorrelationId = index (its CorrelationId!.Value); RenderArrayFilters
            // returns null for a model without array filters
            var collection = CreateCollectionImpl<BsonDocument>(out var executor);
            executor.EnqueueException<BulkWriteOperationResult>(new InvalidOperationException("captured"));
            FilterDefinition<BsonDocument> filter = "{ x : 1 }";
            UpdateDefinition<BsonDocument> update = "{ $set : { 'a.$[e]' : 1 } }";
            var models = new WriteModel<BsonDocument>[]
            {
                new InsertOneModel<BsonDocument>(new BsonDocument("_id", 1)),
                new DeleteManyModel<BsonDocument>(filter),
                new DeleteOneModel<BsonDocument>(filter),
                new ReplaceOneModel<BsonDocument>(filter, new BsonDocument("x", 2)),
                new UpdateManyModel<BsonDocument>(filter, update) { ArrayFilters = new ArrayFilterDefinition[] { new BsonDocumentArrayFilterDefinition<BsonDocument>(new BsonDocument("e", 1)) } },
                new UpdateOneModel<BsonDocument>(filter, update)
            };

            Record.Exception(() => collection.BulkWrite(models)).Message.Should().Be("captured");

            var requests = ((BulkMixedWriteOperation)executor.GetWriteCall<BulkWriteOperationResult>().Operation).Requests.ToList();
            requests.Select(r => r.CorrelationId).Should().Equal(0, 1, 2, 3, 4, 5);
            ((UpdateRequest)requests[4]).ArrayFilters.Should().Equal(new BsonDocument("e", 1));
            ((UpdateRequest)requests[5]).ArrayFilters.Should().BeNull();
            ((UpdateRequest)requests[3]).ArrayFilters.Should().BeNull();
        }

        // ---- Task 7: collection extension methods ----

        public sealed class ExtensionsDocument
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public List<string> Tags { get; set; }
        }

        private static bool IsExpression(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Linq.Expressions.Expression<>);

        [Fact]
        public void IMongoCollectionExtensions_annotations()
        {
            var type = typeof(IMongoCollectionExtensions);
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            methods.Should().HaveCount(108); // the plan said 109 (it counted the class declaration line)
            var parameters = methods.SelectMany(m => m.GetParameters()).ToList();

            // options: the 100 "= null" (98 options + the 2 AsQueryable aggregateOptions; the plan's 101 counted an "== null") and the 4 non-defaulted
            // DeleteMany/DeleteOne(Async)(filter, DeleteOptions options), which forward null to the nullable interface parameter (P3)
            var options = parameters.Where(p => p.Name == "options" || p.Name == "aggregateOptions").ToList();
            options.Should().HaveCount(104);
            options.Count(p => p.HasDefaultValue).Should().Be(100);
            options.Count(p => p.Name == "aggregateOptions").Should().Be(2);
            options.Where(p => !p.HasDefaultValue).Select(p => $"{p.Member.Name}({p.ParameterType.Name})").Should().BeEquivalentTo(
                "DeleteMany(DeleteOptions)", "DeleteManyAsync(DeleteOptions)", "DeleteOne(DeleteOptions)", "DeleteOneAsync(DeleteOptions)");

            // U2: the 8 DistinctMany(Async) Expression<Func<TDocument, IEnumerable<TItem>?>> selectors
            var distinctManySelectors = parameters.Where(p => p.Member.Name.StartsWith("DistinctMany") && p.Name == "field" && IsExpression(p.ParameterType)).ToList();
            distinctManySelectors.Should().HaveCount(8);

            // the only non-NotNull positions are the options and those selector results: receivers, sessions, filters (expression
            // and definition), updates, fields, cursors, fluents, queryables and change-stream cursors are NotNull
            var expected = options.Select(p => $"{Signature((MethodInfo)p.Member)} {p.Name}")
                .Concat(distinctManySelectors.Select(p => $"{Signature((MethodInfo)p.Member)} field<0><1>"))
                .OrderBy(p => p, StringComparer.Ordinal);
            SweepNonNotNullPositions(type).Should().Equal(expected);
            distinctManySelectors.Should().OnlyContain(p => s_context.Create(p).GenericTypeArguments[0].GenericTypeArguments[1].ReadState == NullabilityState.Nullable);

            // every other selector is a filter (Func<TDocument, bool>) or the bare-generic Distinct field (Func<TDocument, TField>)
            var otherSelectors = parameters.Where(p => IsExpression(p.ParameterType)).Except(distinctManySelectors).ToList();
            otherSelectors.Should().OnlyContain(p => (p.Name == "filter" && p.ParameterType.GetGenericArguments()[0].GetGenericArguments()[1] == typeof(bool))
                || (p.Name == "field" && p.Member.Name.StartsWith("Distinct") && p.ParameterType.GetGenericArguments()[0].GetGenericArguments()[1].IsGenericParameter));

            // receivers and sessions are NotNull (P5: the 52 public sessions are guarded; session-less overloads exist)
            methods.Should().OnlyContain(m => m.GetParameters()[0].Name == "collection" && s_context.Create(m.GetParameters()[0]).ReadState == NullabilityState.NotNull);
            var sessions = parameters.Where(p => p.ParameterType == typeof(IClientSessionHandle)).ToList();
            sessions.Should().HaveCount(52);
            sessions.Should().OnlyContain(p => p.Name == "session" && s_context.Create(p).ReadState == NullabilityState.NotNull);
            var filters = parameters.Where(p => p.Name == "filter").ToList();
            filters.Should().HaveCount(100);
            filters.Should().OnlyContain(p => s_context.Create(p).ReadState == NullabilityState.NotNull);

            // P1: the 36 FindOneAndDelete/Replace/Update(Async) results are TProjection?/TDocument? and Task<…?> (no document matched)
            var findOneAnd = methods.Where(m => m.Name.StartsWith("FindOneAnd")).ToList();
            findOneAnd.Should().HaveCount(36);
            foreach (var method in findOneAnd)
            {
                FindOneAndResultFlag(method).Should().Be(2, Signature(method));
                if (method.Name.EndsWith("Async"))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, Signature(method));
                }
            }

            // caller-chosen generics stay bare: the replacement documents
            var replacements = parameters.Where(p => p.ParameterType.IsGenericParameter).ToList();
            replacements.Select(p => p.Name).Distinct().Should().Equal("replacement");
            replacements.Should().HaveCount(16).And.OnlyContain(p => NullableFlag(p, 0) == 1);

            // the private helpers take the null session of the session-less overloads (P5) and the optional options
            var findHelper = Methods(type, "FindHelper").Single();
            AssertParameters(findHelper, "session", "options");
            Return(findHelper).ReadState.Should().Be(NullabilityState.NotNull);
            var asQueryableHelper = Methods(type, "AsQueryableHelper").Single();
            AssertParameters(asQueryableHelper, "session", "aggregateOptions");
            Return(asQueryableHelper).ReadState.Should().Be(NullabilityState.NotNull);
        }

        private static Mock<IMongoCollection<ExtensionsDocument>> CreateExtensionsMockCollection()
        {
            var mockCollection = new Mock<IMongoCollection<ExtensionsDocument>>();
            var settings = new MongoCollectionSettings();
            mockCollection.SetupGet(c => c.DocumentSerializer).Returns(settings.SerializerRegistry.GetSerializer<ExtensionsDocument>());
            mockCollection.SetupGet(c => c.Settings).Returns(settings);
            return mockCollection;
        }

        private static RenderArgs<ExtensionsDocument> ExtensionsRenderArgs(IMongoCollection<ExtensionsDocument> collection) =>
            new RenderArgs<ExtensionsDocument>(collection.DocumentSerializer, collection.Settings.SerializerRegistry);

        [Fact]
        public void IMongoCollectionExtensions_Find_with_a_null_comparison_renders_a_null_filter()
        {
            var collection = CreateExtensionsMockCollection().Object;
            var session = new Mock<IClientSessionHandle>().Object;

            var find = collection.Find(x => x.Name == null);
            find.Filter.Render(ExtensionsRenderArgs(collection)).Should().Be(new BsonDocument("Name", BsonNull.Value));
            var fluent = find.Should().BeOfType<FindFluent<ExtensionsDocument, ExtensionsDocument>>().Subject;
            fluent._session().Should().BeNull(); // the session-less overload passes a null session (FindFluent takes IClientSessionHandle?)
            fluent._options().Should().NotBeNull(); // options: null becomes new FindOptions<TDocument>()

            var findWithSession = collection.Find(session, x => x.Name == null, options: null);
            findWithSession.Filter.Render(ExtensionsRenderArgs(collection)).Should().Be(new BsonDocument("Name", BsonNull.Value));
            var fluentWithSession = findWithSession.Should().BeOfType<FindFluent<ExtensionsDocument, ExtensionsDocument>>().Subject;
            fluentWithSession._session().Should().BeSameAs(session);
            fluentWithSession._options().Should().NotBeNull();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void IMongoCollectionExtensions_DistinctMany_forwards_an_expression_field_rendering_the_member_path(bool async)
        {
            var mockCollection = CreateExtensionsMockCollection();
            var collection = mockCollection.Object;
            FilterDefinition<ExtensionsDocument> filter = "{ Id : 1 }";
            FieldDefinition<ExtensionsDocument, IEnumerable<string>> captured = null;
            var cursor = new Mock<IAsyncCursor<string>>().Object;
            if (async)
            {
                mockCollection
                    .Setup(c => c.DistinctManyAsync(It.IsAny<FieldDefinition<ExtensionsDocument, IEnumerable<string>>>(), filter, It.IsAny<DistinctOptions>(), It.IsAny<CancellationToken>()))
                    .Callback((FieldDefinition<ExtensionsDocument, IEnumerable<string>> f, FilterDefinition<ExtensionsDocument> _, DistinctOptions _, CancellationToken _) => captured = f)
                    .ReturnsAsync(cursor);
                collection.DistinctManyAsync(x => x.Tags, filter).GetAwaiter().GetResult().Should().BeSameAs(cursor);
            }
            else
            {
                mockCollection
                    .Setup(c => c.DistinctMany(It.IsAny<FieldDefinition<ExtensionsDocument, IEnumerable<string>>>(), filter, It.IsAny<DistinctOptions>(), It.IsAny<CancellationToken>()))
                    .Callback((FieldDefinition<ExtensionsDocument, IEnumerable<string>> f, FilterDefinition<ExtensionsDocument> _, DistinctOptions _, CancellationToken _) => captured = f)
                    .Returns(cursor);
                collection.DistinctMany(x => x.Tags, filter).Should().BeSameAs(cursor);
            }

            captured.Should().BeOfType<ExpressionFieldDefinition<ExtensionsDocument, IEnumerable<string>>>();
            var rendered = captured.Render(ExtensionsRenderArgs(collection));
            rendered.FieldName.Should().Be("Tags");
            rendered.ValueSerializer.Should().NotBeNull();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void IMongoCollectionExtensions_FindOneAnd_returns_null_when_no_document_matched(bool async)
        {
            // P1: the collection returns null (the server replied value: null) and the extension methods pass it on
            var mockCollection = CreateExtensionsMockCollection();
            var collection = mockCollection.Object;
            var replacement = new ExtensionsDocument();
            UpdateDefinition<ExtensionsDocument> update = "{ $set : { Name : 'a' } }";
            var projectionOptions = new FindOneAndUpdateOptions<ExtensionsDocument, BsonDocument>();
            if (async)
            {
                mockCollection.Setup(c => c.FindOneAndDeleteAsync(It.IsAny<FilterDefinition<ExtensionsDocument>>(), It.IsAny<FindOneAndDeleteOptions<ExtensionsDocument, ExtensionsDocument>>(), It.IsAny<CancellationToken>())).ReturnsAsync((ExtensionsDocument)null);
                mockCollection.Setup(c => c.FindOneAndReplaceAsync(It.IsAny<FilterDefinition<ExtensionsDocument>>(), replacement, It.IsAny<FindOneAndReplaceOptions<ExtensionsDocument, ExtensionsDocument>>(), It.IsAny<CancellationToken>())).ReturnsAsync((ExtensionsDocument)null);
                mockCollection.Setup(c => c.FindOneAndUpdateAsync(It.IsAny<FilterDefinition<ExtensionsDocument>>(), update, It.IsAny<FindOneAndUpdateOptions<ExtensionsDocument, ExtensionsDocument>>(), It.IsAny<CancellationToken>())).ReturnsAsync((ExtensionsDocument)null);
                mockCollection.Setup(c => c.FindOneAndUpdateAsync(It.IsAny<FilterDefinition<ExtensionsDocument>>(), update, projectionOptions, It.IsAny<CancellationToken>())).ReturnsAsync((BsonDocument)null);

                collection.FindOneAndDeleteAsync(x => x.Id == 1).GetAwaiter().GetResult().Should().BeNull();
                collection.FindOneAndReplaceAsync(x => x.Id == 1, replacement).GetAwaiter().GetResult().Should().BeNull();
                collection.FindOneAndUpdateAsync(x => x.Id == 1, update).GetAwaiter().GetResult().Should().BeNull();
                collection.FindOneAndUpdateAsync(x => x.Id == 1, update, projectionOptions).GetAwaiter().GetResult().Should().BeNull();
            }
            else
            {
                mockCollection.Setup(c => c.FindOneAndDelete(It.IsAny<FilterDefinition<ExtensionsDocument>>(), It.IsAny<FindOneAndDeleteOptions<ExtensionsDocument, ExtensionsDocument>>(), It.IsAny<CancellationToken>())).Returns((ExtensionsDocument)null);
                mockCollection.Setup(c => c.FindOneAndReplace(It.IsAny<FilterDefinition<ExtensionsDocument>>(), replacement, It.IsAny<FindOneAndReplaceOptions<ExtensionsDocument, ExtensionsDocument>>(), It.IsAny<CancellationToken>())).Returns((ExtensionsDocument)null);
                mockCollection.Setup(c => c.FindOneAndUpdate(It.IsAny<FilterDefinition<ExtensionsDocument>>(), update, It.IsAny<FindOneAndUpdateOptions<ExtensionsDocument, ExtensionsDocument>>(), It.IsAny<CancellationToken>())).Returns((ExtensionsDocument)null);
                mockCollection.Setup(c => c.FindOneAndUpdate(It.IsAny<FilterDefinition<ExtensionsDocument>>(), update, projectionOptions, It.IsAny<CancellationToken>())).Returns((BsonDocument)null);

                collection.FindOneAndDelete(x => x.Id == 1).Should().BeNull();
                collection.FindOneAndReplace(x => x.Id == 1, replacement).Should().BeNull();
                collection.FindOneAndUpdate(x => x.Id == 1, update).Should().BeNull();
                collection.FindOneAndUpdate(x => x.Id == 1, update, projectionOptions).Should().BeNull();
            }

            mockCollection.Verify(c => c.FindOneAndUpdate(It.IsAny<ExpressionFilterDefinition<ExtensionsDocument>>(), update, projectionOptions, It.IsAny<CancellationToken>()), async ? Times.Never() : Times.Once());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void IMongoCollectionExtensions_DeleteMany_and_DeleteOne_forward_null_options(bool async)
        {
            // P3: the non-defaulted DeleteOptions parameter accepts null and forwards it to the nullable interface parameter
            var mockCollection = CreateExtensionsMockCollection();
            var collection = mockCollection.Object;
            if (async)
            {
                collection.DeleteManyAsync(x => x.Id == 1, (DeleteOptions)null).GetAwaiter().GetResult();
                collection.DeleteOneAsync(x => x.Id == 1, (DeleteOptions)null).GetAwaiter().GetResult();
                mockCollection.Verify(c => c.DeleteManyAsync(It.IsAny<ExpressionFilterDefinition<ExtensionsDocument>>(), null, default), Times.Once);
                mockCollection.Verify(c => c.DeleteOneAsync(It.IsAny<ExpressionFilterDefinition<ExtensionsDocument>>(), null, default), Times.Once);
            }
            else
            {
                collection.DeleteMany(x => x.Id == 1, (DeleteOptions)null);
                collection.DeleteOne(x => x.Id == 1, (DeleteOptions)null);
                mockCollection.Verify(c => c.DeleteMany(It.IsAny<ExpressionFilterDefinition<ExtensionsDocument>>(), null, default), Times.Once);
                mockCollection.Verify(c => c.DeleteOne(It.IsAny<ExpressionFilterDefinition<ExtensionsDocument>>(), null, default), Times.Once);
            }
        }

        // ---- Task 8: database and client facades ----

        // The declared public methods' parameters with the given names (the allow-list of a facade's nullable positions).
        private static List<ParameterInfo> NamedParameters(Type type, params string[] names) =>
            type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName)
                .SelectMany(m => m.GetParameters())
                .Where(p => names.Contains(p.Name))
                .ToList();

        private static string[] Positions(IEnumerable<ParameterInfo> parameters, string suffix = "") =>
            parameters.Select(p => $"{Signature((MethodInfo)p.Member)} {p.Name}{suffix}").OrderBy(p => p, StringComparer.Ordinal).ToArray();

        // A MongoClient over a mocked cluster source (nothing is registered in ClusterRegistry, nothing connects) and
        // MockOperationExecutor (operations are captured, never sent).
        private static MongoClient CreateMongoClient(out MockOperationExecutor executor)
        {
            var mockCluster = new Mock<IClusterInternal>();
            mockCluster.Setup(c => c.StartSession(It.IsAny<CoreSessionOptions>())).Returns(() => Mock.Of<ICoreSessionHandle>());
            var clusterSource = new Mock<IClusterSource>();
            clusterSource.Setup(s => s.Get(It.IsAny<ClusterKey>())).Returns(mockCluster.Object);
            var mockExecutor = new MockOperationExecutor();
            executor = mockExecutor;
            var settings = new MongoClientSettings { ClusterSource = clusterSource.Object };
            return new MongoClient(settings, client => { mockExecutor.Client = client; return mockExecutor; });
        }

        [Fact]
        public void IMongoDatabase_and_MongoDatabase_annotations()
        {
            foreach (var type in new[] { typeof(IMongoDatabase), typeof(MongoDatabase) })
            {
                // the nullable positions: every options parameter (32 with "= null" and the 4 non-defaulted
                // DropCollection(Async)(…, DropCollectionOptions options), which the shorter overloads call with null and the body
                // tolerates: P3), the 4 RunCommand(Async) readPreference (null means the session's or primary) and the
                // GetCollection settings (null means the database defaults)
                var options = NamedParameters(type, "options");
                options.Should().HaveCount(36, type.Name);
                if (type == typeof(IMongoDatabase))
                {
                    options.Where(p => !p.HasDefaultValue).Select(p => p.Member.Name).Should().BeEquivalentTo("DropCollection", "DropCollection", "DropCollectionAsync", "DropCollectionAsync");
                }

                var readPreferences = NamedParameters(type, "readPreference").Where(p => p.Member.Name.StartsWith("RunCommand")).ToList(); // WithReadPreference is guarded
                readPreferences.Should().HaveCount(4, type.Name);
                var settings = NamedParameters(type, "settings");
                settings.Should().ContainSingle(type.Name);
                SweepNonNotNullPositions(type).Should().Equal(Positions(options.Concat(readPreferences).Concat(settings)), type.Name);

                // sessions are NotNull (P5: guarded; a session-less overload exists for each)
                var sessions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).SelectMany(m => m.GetParameters()).Where(p => p.ParameterType == typeof(IClientSessionHandle)).ToList();
                sessions.Should().HaveCount(22, type.Name);
                sessions.Should().OnlyContain(p => p.Name == "session" && s_context.Create(p).ReadState == NullabilityState.NotNull);

                foreach (var name in new[] { "Client", "DatabaseNamespace", "Settings" })
                {
                    Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{name}");
                }

                // RunCommand returns the caller-chosen TResult bare (not TResult?)
                foreach (var method in Methods(type, "RunCommand"))
                {
                    NullableFlag(method.ReturnParameter.CustomAttributes, method, 0).Should().Be(1, $"{type.Name}.{Signature(method)}");
                }

                foreach (var method in Methods(type, "RunCommandAsync"))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{Signature(method)}");
                    NullableFlag(method.ReturnParameter.CustomAttributes, method, 1).Should().Be(1, $"{type.Name}.{Signature(method)}");
                }
            }

            // the internal implementation carries the interface's nullability (CS8766/CS8767 otherwise)
            ShapeParityMismatches(typeof(MongoDatabase), typeof(IMongoDatabase)).Should().BeEmpty();
        }

        [Fact]
        public void MongoDatabase_private_helpers_annotations()
        {
            var type = typeof(MongoDatabase);
            AssertParameters(type.GetConstructors().Single());
            foreach (var name in new[] { "_client", "_cluster", "_databaseNamespace", "_operationExecutor", "_settings" })
            {
                Field(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            // CreateCollectionHelper(Async) and CreateCreateCollectionOperation take CreateCollectionOptions<TDocument>?:
            // CreateCollection passes null, CoercedFrom results and (by reflection, for a CreateCollectionOptions<TDocument>)
            // the caller's options; the other factories coalesce or test null; explicitReadPreference is null for the
            // 4-argument overloads; collectionName is null for database-level operations; the effective encrypted fields
            // are null for an unencrypted collection; the operation name is the Pass 2e string? OperationName. The aggregate
            // factories receive coalesced options (NotNull).
            SweepDeclaredNonNotNullPositions(type, BindingFlags.NonPublic).Should().Equal(
                "CreateChangeStreamOperation(PipelineDefinition`2,ChangeStreamOptions) options",
                "CreateCollectionHelper(IClientSessionHandle,String,CreateCollectionOptions`1,CancellationToken) options",
                "CreateCollectionHelperAsync(IClientSessionHandle,String,CreateCollectionOptions`1,CancellationToken) options",
                "CreateCreateCollectionOperation(String,CreateCollectionOptions`1) options",
                "CreateCreateViewOperation(String,String,PipelineDefinition`2,CreateViewOptions`1) options",
                "CreateDropCollectionOperation(CollectionNamespace,BsonDocument) effectiveEncryptedFields",
                "CreateListCollectionNamesOperation(ListCollectionNamesOptions) options",
                "CreateListCollectionsOperation(ListCollectionsOptions) options",
                "CreateOperationContext(IClientSessionHandle,Nullable`1,String,String,CancellationToken) collectionName",
                "CreateOperationContext(IClientSessionHandle,Nullable`1,String,String,CancellationToken) operationName",
                "CreateRenameCollectionOperation(String,String,RenameCollectionOptions) options",
                "ExecuteReadOperation(IClientSessionHandle,IReadOperation`1,ReadPreference,Nullable`1,CancellationToken) explicitReadPreference",
                "ExecuteReadOperationAsync(IClientSessionHandle,IReadOperation`1,ReadPreference,Nullable`1,CancellationToken) explicitReadPreference",
                "ExecuteWriteOperation(IClientSessionHandle,IWriteOperation`1,Nullable`1,String,CancellationToken) collectionName",
                "ExecuteWriteOperationAsync(IClientSessionHandle,IWriteOperation`1,Nullable`1,String,CancellationToken) collectionName",
                "GetEffectiveEncryptedFields(IClientSessionHandle,CollectionNamespace,DropCollectionOptions,CancellationToken) options",
                "GetEffectiveEncryptedFields(IClientSessionHandle,CollectionNamespace,DropCollectionOptions,CancellationToken) return",
                "GetEffectiveEncryptedFieldsAsync(IClientSessionHandle,CollectionNamespace,DropCollectionOptions,CancellationToken) options",
                "GetEffectiveEncryptedFieldsAsync(IClientSessionHandle,CollectionNamespace,DropCollectionOptions,CancellationToken) return<0>",
                "GetRenderArgs(IBsonSerializer`1,ExpressionTranslationOptions) translationOptions");

            // the reflection path: CreateCollection finds the generic helpers by name (one method each)
            foreach (var name in new[] { "CreateCollectionHelper", "CreateCollectionHelperAsync", "CreateCreateCollectionOperation" })
            {
                var method = type.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
                method.Should().NotBeNull(name);
                s_context.Create(method.GetParameters().Single(p => p.Name == "options")).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            // P4: the [DisallowNull] X? settings are read in place (one commented '!' where a non-null value is required),
            // not through new private accessors
            type.GetProperties(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(p => p.Name).Should().NotContain(new[] { "ReadConcern", "ReadPreference", "WriteConcern" });
        }

        [Fact]
        public void IMongoDatabaseExtensions_annotations()
        {
            var type = typeof(IMongoDatabaseExtensions);
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            methods.Should().HaveCount(8);
            methods.Should().OnlyContain(m => m.GetParameters()[0].Name == "database" && s_context.Create(m.GetParameters()[0]).ReadState == NullabilityState.NotNull);

            var options = NamedParameters(type, "options", "aggregateOptions");
            options.Should().HaveCount(8).And.OnlyContain(p => p.HasDefaultValue);
            SweepNonNotNullPositions(type).Should().Equal(Positions(options));
            var sessions = methods.SelectMany(m => m.GetParameters()).Where(p => p.ParameterType == typeof(IClientSessionHandle)).ToList();
            sessions.Should().HaveCount(4).And.OnlyContain(p => p.Name == "session" && s_context.Create(p).ReadState == NullabilityState.NotNull);

            // the private helper takes the null session of the session-less AsQueryable (P5 internal plumbing)
            var helper = Methods(type, "AsQueryableHelper").Single();
            AssertParameters(helper, "session", "aggregateOptions");
            Return(helper).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void IMongoClient_and_MongoClient_annotations()
        {
            foreach (var type in new[] { typeof(IMongoClient), typeof(MongoClient) })
            {
                // the nullable positions: every options parameter (the 10 with "= null" and the 8 non-defaulted
                // ListDatabaseNames(Async)/ListDatabases(Async)(…, options), which the shorter overloads call with null and
                // the bodies tolerate: P3) and the GetDatabase settings (null means the client defaults)
                var options = NamedParameters(type, "options");
                options.Should().HaveCount(18, type.Name);
                options.Where(p => !p.HasDefaultValue).Select(p => p.Member.Name).Should().BeEquivalentTo(
                    new[] { "ListDatabaseNames", "ListDatabaseNamesAsync", "ListDatabases", "ListDatabasesAsync" }.SelectMany(n => new[] { n, n }), type.Name);
                var settings = NamedParameters(type, "settings");
                settings.Should().ContainSingle(type.Name);
                SweepNonNotNullPositions(type).Should().Equal(Positions(options.Concat(settings)), type.Name);

                var sessions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).SelectMany(m => m.GetParameters()).Where(p => p.ParameterType == typeof(IClientSessionHandle)).ToList();
                sessions.Should().HaveCount(14, type.Name); // BulkWrite, DropDatabase, Watch 2 each; ListDatabaseNames, ListDatabases 4 each
                sessions.Should().OnlyContain(p => p.Name == "session" && s_context.Create(p).ReadState == NullabilityState.NotNull);
                Property(type, "Cluster").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Property(type, "Settings").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                foreach (var method in Methods(type, "StartSession").Concat(Methods(type, "StartSessionAsync")).Where(m => m.IsPublic))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, Signature(method));
                }
            }

            ShapeParityMismatches(typeof(MongoClient), typeof(IMongoClient)).Should().BeEmpty();

            // the public constructors and AppendMetadata are NotNull (guarded, or FromUrl/FromConnectionString throw)
            foreach (var constructor in typeof(MongoClient).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                AssertParameters(constructor);
            }

            AssertParameters(Method(typeof(MongoClient), "AppendMetadata", typeof(LibraryInfo)));
        }

        [Fact]
        public void MongoClient_private_members_annotations()
        {
            var type = typeof(MongoClient);

            // the auto-encryption controller exists only with AutoEncryptionOptions; the logger only with LoggingSettings
            Field(type, "_libMongoCryptController").ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, "LibMongoCryptController").ReadState.Should().Be(NullabilityState.Nullable);
            Field(type, "_logger").ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { "_cluster", "_operationExecutorFactory", "_operationExecutor", "_settings" })
            {
                Field(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            SweepDeclaredNonNotNullPositions(type, BindingFlags.NonPublic).Should().Equal(
                "CreateChangeStreamOperation(PipelineDefinition`2,ChangeStreamOptions) options",
                "CreateClientBulkWriteOperation(IReadOnlyList`1,ClientBulkWriteOptions) options",
                "CreateListDatabasesOperation(ListDatabasesOptions) options",
                "CreateListDatabasesOptionsFromListDatabaseNamesOptions(ListDatabaseNamesOptions) options",
                "CreateOperationContext(IClientSessionHandle,Nullable`1,String,CancellationToken) operationName", // the Pass 2e string? OperationName
                "StartSession(ClientSessionOptions) options");
        }

        [Fact]
        public void IMongoClientExtensions_annotations()
        {
            var type = typeof(IMongoClientExtensions);
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            methods.Should().HaveCount(5);
            methods.Should().OnlyContain(m => m.GetParameters()[0].Name == "client" && s_context.Create(m.GetParameters()[0]).ReadState == NullabilityState.NotNull);
            var options = NamedParameters(type, "options");
            options.Should().HaveCount(4).And.OnlyContain(p => p.HasDefaultValue);
            SweepNonNotNullPositions(type).Should().Equal(Positions(options));
            AssertParameters(Method(type, "AppendMetadata", typeof(IMongoClient), typeof(LibraryInfo)));

            var getClusterInternal = Methods(type, "GetClusterInternal").Single();
            AssertParameters(getClusterInternal);
            Return(getClusterInternal).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void MongoClient_constructors_settings_and_GetDatabase_behavior()
        {
            Record.Exception(() => new MongoClient((MongoClientSettings)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("settings");
            Record.Exception(() => new MongoClient((MongoUrl)null)).Should().BeOfType<NullReferenceException>(); // MongoClientSettings.FromUrl(null), as before (1i)
            Record.Exception(() => new MongoClient((string)null)).Should().BeOfType<ArgumentNullException>();

            using var client = CreateMongoClient(out _);
            client.LibMongoCryptController.Should().BeNull(); // no AutoEncryptionOptions
            client.Settings.ReadConcern.Should().NotBeNull();
            client.Settings.WriteConcern.Should().NotBeNull();

            // GetDatabase applies the client defaults, so the [DisallowNull] X? database concerns are non-null; a database
            // name is required
            foreach (var database in new[] { client.GetDatabase("d"), client.GetDatabase("d", null), client.GetDatabase("d", new MongoDatabaseSettings()) })
            {
                database.Settings.IsFrozen.Should().BeTrue();
                database.Settings.ReadConcern.Should().Be(client.Settings.ReadConcern);
                database.Settings.ReadPreference.Should().Be(client.Settings.ReadPreference);
                database.Settings.WriteConcern.Should().Be(client.Settings.WriteConcern);
                database.GetCollection<BsonDocument>("c", null).Settings.WriteConcern.Should().Be(client.Settings.WriteConcern);
                database.WithReadConcern(ReadConcern.Majority).Settings.WriteConcern.Should().Be(client.Settings.WriteConcern);
            }

            Record.Exception(() => client.GetDatabase(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("databaseName");
            Record.Exception(() => client.GetDatabase("d").GetCollection<BsonDocument>(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("name");

            // StartSession(null) uses default options and returns a non-null handle
            foreach (var session in new[] { client.StartSession(null), client.StartSessionAsync(null).GetAwaiter().GetResult() })
            {
                session.Should().NotBeNull();
                session.Options.Should().NotBeNull();
                session.Client.Should().BeSameAs(client);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MongoClient_null_options_are_accepted(bool async)
        {
            using var client = CreateMongoClient(out var executor);
            var emptyCursor = new Mock<IAsyncCursor<BsonDocument>>().Object;

            // ListDatabaseNames(null) lists names only; ListDatabases(null) uses default options
            executor.EnqueueResult(emptyCursor);
            _ = async ? client.ListDatabaseNamesAsync((ListDatabaseNamesOptions)null).GetAwaiter().GetResult() : client.ListDatabaseNames((ListDatabaseNamesOptions)null);
            var listDatabaseNames = (ListDatabasesOperation)executor.GetReadCall<IAsyncCursor<BsonDocument>>().Operation;
            listDatabaseNames.NameOnly.Should().BeTrue();
            listDatabaseNames.Filter.Should().BeNull();
            _ = async ? client.ListDatabasesAsync((ListDatabasesOptions)null).GetAwaiter().GetResult() : client.ListDatabases((ListDatabasesOptions)null);
            var listDatabases = (ListDatabasesOperation)executor.GetReadCall<IAsyncCursor<BsonDocument>>().Operation;
            listDatabases.NameOnly.Should().NotHaveValue();

            // Watch() passes the client's (non-null) read concern
            _ = async ? client.WatchAsync().GetAwaiter().GetResult() : client.Watch();
            var changeStream = (ChangeStreamOperation<ChangeStreamDocument<BsonDocument>>)executor.GetReadCall<IChangeStreamCursor<ChangeStreamDocument<BsonDocument>>>().Operation;
            changeStream.ReadConcern.Should().Be(client.Settings.ReadConcern);

            // BulkWrite(models, null) takes the client's write concern
            var models = new BulkWriteModel[] { new BulkWriteInsertOneModel<BsonDocument>("d.c", new BsonDocument("_id", 1)) };
            _ = async ? client.BulkWriteAsync(models, null).GetAwaiter().GetResult() : client.BulkWrite(models, null);
            var bulkWrite = (ClientBulkWriteOperation)executor.GetWriteCall<ClientBulkWriteResult>().Operation;
            bulkWrite.WriteConcern.Should().Be(client.Settings.WriteConcern);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MongoDatabase_null_options_are_accepted_and_the_CreateCollection_reflection_path_works(bool async)
        {
            using var client = CreateMongoClient(out var executor);
            var database = client.GetDatabase("d").WithReadConcern(ReadConcern.Majority);

            // CreateCollection: null options, non-generic options (CoercedFrom) and generic options (the generic helper is
            // invoked by reflection by name)
            // The POCO case is the only one that cannot be satisfied by skipping reflection (CoercedFrom to BsonDocument is a cast).
            var options = new CreateCollectionOptions[]
            {
                null,
                new CreateCollectionOptions { MaxDocuments = 1 },
                new CreateCollectionOptions<BsonDocument> { Validator = "{ a : 1 }" },
                new CreateCollectionOptions<CreateCollectionPoco> { Validator = new ExpressionFilterDefinition<CreateCollectionPoco>(x => x.Value == 1) }
            };
            foreach (var option in options)
            {
                if (async)
                {
                    database.CreateCollectionAsync("c", option).GetAwaiter().GetResult();
                }
                else
                {
                    database.CreateCollection("c", option);
                }

                var create = (CreateCollectionOperation)executor.GetWriteCall<BsonDocument>().Operation;
                create.CollectionNamespace.FullName.Should().Be("d.c");
                create.WriteConcern.Should().Be(database.Settings.WriteConcern);
                create.MaxDocuments.Should().Be(option is CreateCollectionOptions && option.GetType() == typeof(CreateCollectionOptions) ? (long?)1 : null);
                create.Validator.Should().Be(option is CreateCollectionOptions<BsonDocument> || option is CreateCollectionOptions<CreateCollectionPoco> ? new BsonDocument("a", 1) : null);
            }

            // DropCollection with null options (no encrypted fields: GetEffectiveEncryptedFields returns null)
            if (async)
            {
                database.DropCollectionAsync("c", (DropCollectionOptions)null).GetAwaiter().GetResult();
            }
            else
            {
                database.DropCollection("c", (DropCollectionOptions)null);
            }

            ((DropCollectionOperation)executor.GetWriteCall<BsonDocument>().Operation).CollectionNamespace.FullName.Should().Be("d.c");

            // RenameCollection with null options
            if (async)
            {
                database.RenameCollectionAsync("a", "b").GetAwaiter().GetResult();
            }
            else
            {
                database.RenameCollection("a", "b");
            }

            ((RenameCollectionOperation)executor.GetWriteCall<BsonDocument>().Operation).DropTarget.Should().NotHaveValue();

            // RunCommand with a null read preference reads from the primary
            _ = async ? database.RunCommandAsync<BsonDocument>("{ ping : 1 }").GetAwaiter().GetResult() : database.RunCommand<BsonDocument>("{ ping : 1 }");
            var runCommand = executor.GetReadCall<BsonDocument>();
            ((ReadCommandOperation<BsonDocument>)runCommand.Operation).Command.Should().Be(new BsonDocument("ping", 1));
            runCommand.ReadPreference.Should().Be(ReadPreference.Primary);

            // Watch() passes the database's read concern (the one settings read that needs a non-null value)
            _ = async ? database.WatchAsync().GetAwaiter().GetResult() : database.Watch();
            var changeStream = (ChangeStreamOperation<ChangeStreamDocument<BsonDocument>>)executor.GetReadCall<IChangeStreamCursor<ChangeStreamDocument<BsonDocument>>>().Operation;
            changeStream.ReadConcern.Should().Be(ReadConcern.Majority);

            // ListCollectionNames(null)
            executor.EnqueueResult(new Mock<IAsyncCursor<BsonDocument>>().Object);
            _ = async ? database.ListCollectionNamesAsync((ListCollectionNamesOptions)null).GetAwaiter().GetResult() : database.ListCollectionNames((ListCollectionNamesOptions)null);
            ((ListCollectionsOperation)executor.GetReadCall<IAsyncCursor<BsonDocument>>().Operation).Filter.Should().BeNull();
        }

        [Fact]
        public void IMongoDatabaseExtensions_and_IMongoClientExtensions_forward_null_options()
        {
            var mockDatabase = new Mock<IMongoDatabase>();
            var database = mockDatabase.Object;
            var session = new Mock<IClientSessionHandle>().Object;

            // Aggregate() starts a session-less fluent with default options; Aggregate(session) keeps the session
            database.Aggregate().ToCursor();
            mockDatabase.Verify(d => d.Aggregate(It.IsAny<PipelineDefinition<NoPipelineInput, NoPipelineInput>>(), It.Is<AggregateOptions>(o => o != null), default), Times.Once);
            database.Aggregate(session, null).ToCursor();
            mockDatabase.Verify(d => d.Aggregate(session, It.IsAny<PipelineDefinition<NoPipelineInput, NoPipelineInput>>(), It.Is<AggregateOptions>(o => o != null), default), Times.Once);

            database.Watch();
            mockDatabase.Verify(d => d.Watch(It.IsAny<EmptyPipelineDefinition<ChangeStreamDocument<BsonDocument>>>(), null, default), Times.Once);
            database.WatchAsync(session);
            mockDatabase.Verify(d => d.WatchAsync(session, It.IsAny<EmptyPipelineDefinition<ChangeStreamDocument<BsonDocument>>>(), null, default), Times.Once);

            var mockClient = new Mock<IMongoClient>();
            mockClient.Object.Watch();
            mockClient.Verify(c => c.Watch(It.IsAny<EmptyPipelineDefinition<ChangeStreamDocument<BsonDocument>>>(), null, default), Times.Once);
            mockClient.Object.WatchAsync(session);
            mockClient.Verify(c => c.WatchAsync(session, It.IsAny<EmptyPipelineDefinition<ChangeStreamDocument<BsonDocument>>>(), null, default), Times.Once);
        }
    }
}
#endif
