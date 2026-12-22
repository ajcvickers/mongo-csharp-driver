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
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Configuration;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Operations;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders;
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
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                ?? type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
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
        // and bare generic type parameters are skipped (reflection reports a bare type parameter as Unknown/TFM-variable).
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

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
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

        private static readonly string[] __clusterKeyNullable =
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
            referenceProperties.Select(p => p.Name).Should().Contain(__clusterKeyNullable);
            referenceProperties.Should().HaveCount(15, "12 nullable members plus Compressors, Servers and SrvServiceName");

            foreach (var property in referenceProperties)
            {
                var expected = __clusterKeyNullable.Contains(property.Name) ? NullabilityState.Nullable : NullabilityState.NotNull;
                __context.Create(property).ReadState.Should().Be(expected, $"ClusterKey.{property.Name}");

                // ToClusterKey fills each member from the same-named MongoClientSettings member (CryptClientSettings comes
                // from the nullable AutoEncryptionOptions)
                var settingsProperty = typeof(MongoClientSettings).GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance);
                if (settingsProperty != null)
                {
                    __context.Create(settingsProperty).ReadState.Should().Be(expected, $"MongoClientSettings.{property.Name} feeds ClusterKey.{property.Name}");
                }
            }

            var constructor = type.GetConstructors().Single();
            AssertParameters(constructor, __clusterKeyNullable.Select(n => char.ToLowerInvariant(n[0]) + n.Substring(1)).ToArray());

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
            return __context.Create(field);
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
                    positions.AddRange(NonNotNullPositions(__context.Create(method.ReturnParameter), signature + " return"));
                }

                foreach (var parameter in method.GetParameters())
                {
                    positions.AddRange(NonNotNullPositions(__context.Create(parameter), $"{signature} {parameter.Name}"));
                }
            }

            foreach (var property in type.GetProperties(flags))
            {
                positions.AddRange(NonNotNullPositions(__context.Create(property), property.Name));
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
                    var expected = Shape(__context.Create(interfaceParameter)) + (bare ? " flag " + NullableFlag(interfaceParameter, 0) : "");
                    var actual = Shape(__context.Create(targetParameter)) + (bare ? " flag " + NullableFlag(targetParameter, 0) : "");
                    if (expected != actual)
                    {
                        mismatches.Add($"{implementer.Name}.{Signature(targetMethod)} {name}: {actual} vs {@interface.Name} {expected}");
                    }
                }
            }

            return mismatches;
        }

        private static readonly string[] __findFluentNullablePositions =
        {
            "As(IBsonSerializer`1) resultSerializer",
            "Project(ProjectionDefinition`2) projection",
            "Sort(SortDefinition`1) sort",
            "ToString(ExpressionTranslationOptions) translationOptions"
        };

        [Fact]
        public void IFindFluent_and_FindFluentBase_annotations()
        {
            SweepNonNotNullPositions(typeof(IFindFluent<,>)).Should().Equal(__findFluentNullablePositions);
            SweepNonNotNullPositions(typeof(IOrderedFindFluent<,>)).Should().BeEmpty();
            typeof(IOrderedFindFluent<,>).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Should().BeEmpty();
            SweepNonNotNullPositions(typeof(FindFluentBase<,>)).Should().Equal(__findFluentNullablePositions);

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
            objectSelectors.Should().OnlyContain(p => __context.Create(p).GenericTypeArguments[0].GenericTypeArguments[1].ReadState == NullabilityState.Nullable);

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
    }
}
#endif
