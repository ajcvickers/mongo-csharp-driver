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
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Authentication;
using MongoDB.Driver.Authentication.Gssapi.Libgssapi;
using MongoDB.Driver.Authentication.Oidc;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Clusters.ServerSelectors;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Operations;
using MongoDB.Driver.Core.Operations.ElementNameValidators;
using MongoDB.Driver.Core.Servers;
using MongoDB.Driver.Core.WireProtocol;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders;
using Moq;
using Xunit;

namespace MongoDB.Driver.Core.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver topology, connection and session types
    // (Core/Clusters, Core/Servers, Core/Connections, Core/Bindings, ...): annotations that encode a deliberate decision
    // must be visible to consumers through reflection. These tests never connect to a server.
    public class NullableTopologyContractTests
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

        private static readonly ClusterId __clusterId = new ClusterId(1);
        private static readonly DnsEndPoint __endPoint1 = new DnsEndPoint("localhost", 27017);
        private static readonly DnsEndPoint __endPoint2 = new DnsEndPoint("localhost", 27018);
        private static readonly DnsEndPoint __endPoint3 = new DnsEndPoint("localhost", 27019);

        private static ServerDescription CreateServerDescription(
            EndPoint endPoint,
            ServerType type,
            TagSet tags = null,
            TimeSpan? averageRoundTripTime = null)
        {
            return new ServerDescription(
                new ServerId(__clusterId, endPoint),
                endPoint,
                averageRoundTripTime: averageRoundTripTime ?? TimeSpan.FromMilliseconds(1),
                state: ServerState.Connected,
                tags: tags,
                type: type,
                wireVersionRange: new Range<int>(0, 25));
        }

        private static ClusterDescription CreateClusterDescription(ClusterType type, params ServerDescription[] servers) =>
            new ClusterDescription(__clusterId, directConnection: false, dnsMonitorException: null, type, servers);

        private static void AssertEqualsMembersAcceptNull(Type type)
        {
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.Equals(object)");
            Param(Method(type, nameof(object.Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.Equals({type.Name})");
            Return(Method(type, nameof(object.ToString), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.ToString()");
        }

        // ---- enums (directive only) ----

        [Fact]
        public void Topology_enums_should_be_unchanged()
        {
            Enum.GetNames(typeof(ClusterState)).Should().Equal("Disconnected", "Connected");
            Enum.GetNames(typeof(ClusterType)).Should().Equal("Unknown", "Standalone", "ReplicaSet", "Sharded", "LoadBalanced");
            Enum.GetNames(typeof(ServerState)).Should().Equal("Disconnected", "Connected");
            Enum.GetNames(typeof(ServerMonitoringMode)).Should().Equal("Auto", "Poll", "Stream");
            ServerType.ReplicaSetPrimary.ToClusterType().Should().Be(ClusterType.ReplicaSet);
            ServerType.ShardRouter.IsWritable().Should().BeTrue();
        }

        // ---- ClusterId, ElectionId ----

        [Fact]
        public void ClusterId_equality_members_should_accept_null()
        {
            AssertEqualsMembersAcceptNull(typeof(ClusterId));

            var clusterId = new ClusterId(7);
            clusterId.Equals((object)null).Should().BeFalse();
            clusterId.Equals((ClusterId)null).Should().BeFalse();
            clusterId.Equals(new ClusterId(7)).Should().BeTrue();
            clusterId.ToString().Should().Be("7");
        }

        [Fact]
        public void ElectionId_comparison_and_equality_members_should_accept_null()
        {
            AssertEqualsMembersAcceptNull(typeof(ElectionId));
            Param(Method(typeof(ElectionId), nameof(ElectionId.CompareTo), typeof(ElectionId)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            var objectId = ObjectId.GenerateNewId();
            var electionId = new ElectionId(objectId);
            electionId.CompareTo(null).Should().Be(1);
            electionId.Equals((object)null).Should().BeFalse();
            electionId.Equals((ElectionId)null).Should().BeFalse();
            electionId.Equals(new ElectionId(objectId)).Should().BeTrue();
            electionId.ToString().Should().Be(objectId.ToString());
        }

        // ---- ServerId ----

        [Fact]
        public void ServerId_should_guard_its_identity_members()
        {
            var ctor = Constructor(typeof(ServerId), typeof(ClusterId), typeof(EndPoint));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ServerId), nameof(ServerId.ClusterId)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ServerId), nameof(ServerId.EndPoint)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsMembersAcceptNull(typeof(ServerId));

            var exception = Record.Exception(() => new ServerId(null, __endPoint1));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("clusterId");
            exception = Record.Exception(() => new ServerId(__clusterId, null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("endPoint");

            var serverId = new ServerId(__clusterId, __endPoint1);
            serverId.ClusterId.Should().BeSameAs(__clusterId);
            serverId.EndPoint.Should().BeSameAs(__endPoint1);
            serverId.Equals((object)null).Should().BeFalse();
            serverId.Equals((ServerId)null).Should().BeFalse();
            serverId.Equals(new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017))).Should().BeTrue();
            serverId.ToString().Should().NotBeNull();
        }

        // ---- TopologyVersion ----

        [Fact]
        public void TopologyVersion_comparisons_should_accept_null()
        {
            foreach (var name in new[] { "CompareTopologyVersion", "IsFresherThan", "IsFresherThanOrEqualTo", "IsStalerThan", "IsStalerThanOrEqualTo" })
            {
                var method = Method(typeof(TopologyVersion), name, typeof(TopologyVersion), typeof(TopologyVersion));
                Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable, name);
                Param(method, 1).WriteState.Should().Be(NullabilityState.Nullable, name);
            }
            AssertEqualsMembersAcceptNull(typeof(TopologyVersion));
            Return(Method(typeof(TopologyVersion), nameof(TopologyVersion.ToBsonDocument), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);

            var topologyVersion = new TopologyVersion(ObjectId.GenerateNewId(), 1);
            TopologyVersion.CompareTopologyVersion(null, topologyVersion).Should().Be(-1);
            TopologyVersion.CompareTopologyVersion(topologyVersion, null).Should().Be(-1);
            TopologyVersion.CompareTopologyVersion(null, null).Should().Be(-1);
            TopologyVersion.IsStalerThan(null, topologyVersion).Should().BeTrue();
            TopologyVersion.IsFresherThan(topologyVersion, null).Should().BeFalse();
            topologyVersion.Equals((object)null).Should().BeFalse();
            topologyVersion.Equals((TopologyVersion)null).Should().BeFalse();
            topologyVersion.ToBsonDocument().Should().NotBeNull();
            topologyVersion.ToString().Should().NotBeNull();
        }

        [Fact]
        public void TopologyVersion_FromBsonDocument_should_return_null_when_the_document_is_not_a_topology_version()
        {
            var method = Method(typeof(TopologyVersion), nameof(TopologyVersion.FromBsonDocument), typeof(BsonDocument));
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);

            var fromResponse = Method(typeof(TopologyVersion), "FromMongoCommandResponse", typeof(BsonDocument));
            Param(fromResponse, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(fromResponse).ReadState.Should().Be(NullabilityState.Nullable);

            var processId = ObjectId.GenerateNewId();
            TopologyVersion.FromBsonDocument(new BsonDocument()).Should().BeNull();
            TopologyVersion.FromBsonDocument(new BsonDocument { { "processId", processId }, { "counter", 1 } }).Should().BeNull(); // counter must be an Int64
            TopologyVersion.FromBsonDocument(new BsonDocument { { "processId", processId }, { "counter", 1L } }).Should().Be(new TopologyVersion(processId, 1));
            Record.Exception(() => TopologyVersion.FromBsonDocument(null)).Should().BeOfType<NullReferenceException>(); // unguarded (unchanged)
            fromResponse.Invoke(null, new object[] { null }).Should().BeNull();
        }

        // ---- ReplicaSetConfig ----

        [Fact]
        public void ReplicaSetConfig_should_have_nullable_name_and_primary()
        {
            var ctor = Constructor(typeof(ReplicaSetConfig), typeof(IEnumerable<EndPoint>), typeof(string), typeof(EndPoint), typeof(int?));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor, 2).WriteState.Should().Be(NullabilityState.Nullable);
            Property(typeof(ReplicaSetConfig), nameof(ReplicaSetConfig.Members)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ReplicaSetConfig), nameof(ReplicaSetConfig.Members)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ReplicaSetConfig), nameof(ReplicaSetConfig.Name)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(ReplicaSetConfig), nameof(ReplicaSetConfig.Primary)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(ReplicaSetConfig), nameof(ReplicaSetConfig.Empty)).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(ReplicaSetConfig), nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(typeof(ReplicaSetConfig), nameof(object.Equals), typeof(ReplicaSetConfig)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            var exception = Record.Exception(() => new ReplicaSetConfig(null, "rs", null, null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("members");

            var empty = ReplicaSetConfig.Empty;
            empty.Members.Should().BeEmpty();
            empty.Name.Should().BeNull();
            empty.Primary.Should().BeNull();
            empty.Version.Should().NotHaveValue();
            empty.Equals((object)null).Should().BeFalse();
            empty.Equals((ReplicaSetConfig)null).Should().BeFalse();
            empty.Equals(new ReplicaSetConfig(Enumerable.Empty<EndPoint>(), null, null, null)).Should().BeTrue();

            var config = new ReplicaSetConfig(new[] { __endPoint1 }, "rs", __endPoint1, 3);
            config.Name.Should().Be("rs");
            config.Primary.Should().BeSameAs(__endPoint1);
            config.Members.Should().Equal(__endPoint1);
        }

        // ---- ServerDescription ----

        private static readonly string[] __serverDescriptionNullableOptionals =
        {
            "canonicalEndPoint", "electionId", "heartbeatException", "replicaSetConfig", "tags", "topologyVersion", "wireVersionRange"
        };

        private static readonly string[] __serverDescriptionNullableProperties =
        {
            "CanonicalEndPoint", "ElectionId", "HeartbeatException", "ReplicaSetConfig", "Tags", "TopologyVersion", "WireVersionRange"
        };

        public static IEnumerable<object[]> ServerDescriptionFactoryMethods() =>
            new[]
            {
                new object[] { "ctor" },
                new object[] { nameof(ServerDescription.With) }
            };

        private static MethodBase ServerDescriptionFactoryMethod(string name) =>
            name == "ctor"
                ? typeof(ServerDescription).GetConstructors().Single()
                : typeof(ServerDescription).GetMethod(name);

        [Theory]
        [MemberData(nameof(ServerDescriptionFactoryMethods))]
        public void ServerDescription_optional_reference_arguments_should_have_the_expected_nullability(string name)
        {
            var method = ServerDescriptionFactoryMethod(name);
            var referenceOptionals = 0;

            foreach (var parameter in method.GetParameters())
            {
                if (!parameter.ParameterType.IsGenericType || parameter.ParameterType.GetGenericTypeDefinition() != typeof(Optional<>))
                {
                    // the identity arguments of the constructor
                    parameter.Name.Should().BeOneOf("serverId", "endPoint");
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, parameter.Name);
                    continue;
                }

                var valueType = parameter.ParameterType.GetGenericArguments()[0];
                if (valueType.IsValueType)
                {
                    continue;
                }

                var expected = __serverDescriptionNullableOptionals.Contains(parameter.Name) ? NullabilityState.Nullable : NullabilityState.NotNull;
                __context.Create(parameter).GenericTypeArguments[0].WriteState.Should().Be(expected, $"{name}({parameter.Name})");
                referenceOptionals++;
            }

            referenceOptionals.Should().Be(8, "reasonChanged plus the seven optional pieces");
        }

        [Fact]
        public void ServerDescription_reference_properties_should_have_the_expected_nullability()
        {
            var referenceProperties = 0;
            foreach (var property in typeof(ServerDescription).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => !p.PropertyType.IsValueType))
            {
                var expected = __serverDescriptionNullableProperties.Contains(property.Name) ? NullabilityState.Nullable : NullabilityState.NotNull;
                __context.Create(property).ReadState.Should().Be(expected, property.Name);
                referenceProperties++;
            }

            referenceProperties.Should().Be(10, "EndPoint, ReasonChanged, ServerId plus the seven optional pieces");
        }

        [Fact]
        public void ServerDescription_methods_should_have_the_expected_nullability()
        {
            AssertEqualsMembersAcceptNull(typeof(ServerDescription));
            Return(Method(typeof(ServerDescription), nameof(ServerDescription.With), ServerDescriptionFactoryMethod(nameof(ServerDescription.With)).GetParameters().Select(p => p.ParameterType).ToArray())).ReadState.Should().Be(NullabilityState.NotNull);
            var withHeartbeatException = Method(typeof(ServerDescription), nameof(ServerDescription.WithHeartbeatException), typeof(Exception));
            Param(withHeartbeatException, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withHeartbeatException).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(ServerDescription), nameof(ServerDescription.SdamEquals), typeof(ServerDescription)), 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void ServerDescription_should_guard_its_identity_and_leave_the_optional_pieces_null_by_default()
        {
            var serverId = new ServerId(__clusterId, __endPoint1);

            var exception = Record.Exception(() => new ServerDescription(null, __endPoint1));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("serverId");
            exception = Record.Exception(() => new ServerDescription(serverId, null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("endPoint");

            var description = new ServerDescription(serverId, __endPoint1);
            description.ServerId.Should().BeSameAs(serverId);
            description.EndPoint.Should().BeSameAs(__endPoint1);
            description.ReasonChanged.Should().Be("NotSpecified");
            description.CanonicalEndPoint.Should().BeNull();
            description.ElectionId.Should().BeNull();
            description.HeartbeatException.Should().BeNull();
            description.ReplicaSetConfig.Should().BeNull();
            description.Tags.Should().BeNull();
            description.TopologyVersion.Should().BeNull();
            description.WireVersionRange.Should().BeNull();
            description.LastWriteTimestamp.Should().NotHaveValue();
            description.LogicalSessionTimeout.Should().NotHaveValue();
            description.IsCompatibleWithDriver.Should().BeTrue();
            Record.Exception(() => description.MaxWireVersion).Should().BeOfType<InvalidOperationException>();
            description.ToString().Should().NotBeNull();
            description.Equals((object)null).Should().BeFalse();
            description.Equals((ServerDescription)null).Should().BeFalse();
        }

        [Fact]
        public void ServerDescription_With_should_set_and_clear_the_optional_pieces()
        {
            var serverId = new ServerId(__clusterId, __endPoint1);
            var electionId = new ElectionId(ObjectId.GenerateNewId());
            var heartbeatException = new InvalidOperationException("heartbeat");
            var replicaSetConfig = new ReplicaSetConfig(new[] { __endPoint1 }, "rs", __endPoint1, 1);
            var tags = new TagSet(new[] { new Tag("dc", "east") });
            var topologyVersion = new TopologyVersion(ObjectId.GenerateNewId(), 1);
            var wireVersionRange = new Range<int>(0, 25);

            var description = new ServerDescription(serverId, __endPoint1).With(
                canonicalEndPoint: __endPoint1,
                electionId: electionId,
                heartbeatException: heartbeatException,
                replicaSetConfig: replicaSetConfig,
                tags: tags,
                topologyVersion: topologyVersion,
                wireVersionRange: wireVersionRange);

            description.CanonicalEndPoint.Should().BeSameAs(__endPoint1);
            description.ElectionId.Should().BeSameAs(electionId);
            description.HeartbeatException.Should().BeSameAs(heartbeatException);
            description.ReplicaSetConfig.Should().BeSameAs(replicaSetConfig);
            description.Tags.Should().BeSameAs(tags);
            description.TopologyVersion.Should().BeSameAs(topologyVersion);
            description.WireVersionRange.Should().BeSameAs(wireVersionRange);
            description.ReasonChanged.Should().Be("NotSpecified");

            // an explicit null clears an optional piece; an unspecified argument keeps it
            var cleared = description.With(
                reasonChanged: "Cleared",
                canonicalEndPoint: null,
                electionId: null,
                heartbeatException: null,
                replicaSetConfig: null,
                tags: null,
                topologyVersion: null,
                wireVersionRange: null);
            cleared.ReasonChanged.Should().Be("Cleared");
            cleared.CanonicalEndPoint.Should().BeNull();
            cleared.ElectionId.Should().BeNull();
            cleared.HeartbeatException.Should().BeNull();
            cleared.ReplicaSetConfig.Should().BeNull();
            cleared.Tags.Should().BeNull();
            cleared.TopologyVersion.Should().BeNull();
            cleared.WireVersionRange.Should().BeNull();
            description.With(reasonChanged: "Kept").Tags.Should().BeSameAs(tags);

            var failed = cleared.WithHeartbeatException(heartbeatException);
            failed.HeartbeatException.Should().BeSameAs(heartbeatException);
            failed.ReasonChanged.Should().Be("HeartbeatFailed");
            failed.SdamEquals(cleared).Should().BeFalse();
            cleared.SdamEquals(cleared.With(reasonChanged: "Other")).Should().BeTrue();

            // unguarded (unchanged): a null reasonChanged is stored and Equals then throws NullReferenceException
            var timestamp = DateTime.UtcNow;
            var nullReason = new ServerDescription(serverId, __endPoint1, reasonChanged: new Optional<string>(null), lastUpdateTimestamp: timestamp);
            nullReason.ReasonChanged.Should().BeNull();
            Record.Exception(() => nullReason.Equals(new ServerDescription(serverId, __endPoint1, lastUpdateTimestamp: timestamp))).Should().BeOfType<NullReferenceException>();
        }

        // ---- ClusterDescription ----

        [Fact]
        public void ClusterDescription_members_should_have_the_expected_nullability()
        {
            var type = typeof(ClusterDescription);
            var ctor = Constructor(type, typeof(ClusterId), typeof(bool), typeof(Exception), typeof(ClusterType), typeof(IEnumerable<ServerDescription>));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 2).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor, 4).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor, 4).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ClusterDescription.ClusterId)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ClusterDescription.DnsMonitorException)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(ClusterDescription.Servers)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ClusterDescription.Servers)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsMembersAcceptNull(type);
            Param(Method(type, "SdamEquals", type), 0).WriteState.Should().Be(NullabilityState.Nullable);

            var withDnsMonitorException = Method(type, nameof(ClusterDescription.WithDnsMonitorException), typeof(Exception));
            Param(withDnsMonitorException, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(withDnsMonitorException).ReadState.Should().Be(NullabilityState.NotNull);
            var withServerDescription = Method(type, nameof(ClusterDescription.WithServerDescription), typeof(ServerDescription));
            Param(withServerDescription, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withServerDescription).ReadState.Should().Be(NullabilityState.NotNull);
            var withoutServerDescription = Method(type, nameof(ClusterDescription.WithoutServerDescription), typeof(EndPoint));
            Param(withoutServerDescription, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withoutServerDescription).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(ClusterDescription.WithType), typeof(ClusterType))).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void ClusterDescription_should_guard_its_identity_and_accept_null_optional_arguments()
        {
            var exception = Record.Exception(() => new ClusterDescription(null, false, null, ClusterType.Unknown, Enumerable.Empty<ServerDescription>()));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("clusterId");

            // a null servers sequence means no servers
            var empty = new ClusterDescription(__clusterId, false, null, ClusterType.Unknown, null);
            empty.Servers.Should().BeEmpty();
            empty.DnsMonitorException.Should().BeNull();
            empty.LogicalSessionTimeout.Should().NotHaveValue();
            empty.State.Should().Be(ClusterState.Disconnected);
            empty.ToString().Should().NotBeNull();
            empty.Equals((object)null).Should().BeFalse();
            empty.Equals((ClusterDescription)null).Should().BeFalse();

            var dnsException = new InvalidOperationException("dns");
            var withDns = empty.WithDnsMonitorException(dnsException);
            withDns.DnsMonitorException.Should().BeSameAs(dnsException);
            withDns.ToString().Should().Contain("DnsMonitorException");
            withDns.WithDnsMonitorException(null).DnsMonitorException.Should().BeNull();
            empty.WithDnsMonitorException(null).Should().BeSameAs(empty);

            exception = Record.Exception(() => empty.WithServerDescription(null));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");

            var server = CreateServerDescription(__endPoint1, ServerType.Standalone);
            var withServer = empty.WithType(ClusterType.Standalone).WithServerDescription(server);
            withServer.Servers.Should().Equal(server);
            withServer.State.Should().Be(ClusterState.Connected);
            withServer.WithoutServerDescription(__endPoint2).Should().BeSameAs(withServer);
            withServer.WithoutServerDescription(__endPoint1).Servers.Should().BeEmpty();
            // unguarded (unchanged): a null end point matches no server
            withServer.WithoutServerDescription(null).Should().BeSameAs(withServer);
        }

        // ---- event args ----

        [Fact]
        public void Description_changed_event_args_should_guard_both_descriptions()
        {
            foreach (var type in new[] { typeof(ClusterDescriptionChangedEventArgs), typeof(ServerDescriptionChangedEventArgs) })
            {
                var ctor = type.GetConstructors().Single();
                Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{property.Name}");
                }
            }

            var oldCluster = CreateClusterDescription(ClusterType.Unknown);
            var newCluster = oldCluster.WithType(ClusterType.Standalone);
            var clusterArgs = new ClusterDescriptionChangedEventArgs(oldCluster, newCluster);
            clusterArgs.OldClusterDescription.Should().BeSameAs(oldCluster);
            clusterArgs.NewClusterDescription.Should().BeSameAs(newCluster);
            Record.Exception(() => new ClusterDescriptionChangedEventArgs(null, newCluster)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("oldClusterDescription");
            Record.Exception(() => new ClusterDescriptionChangedEventArgs(oldCluster, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("newClusterDescription");

            var oldServer = new ServerDescription(new ServerId(__clusterId, __endPoint1), __endPoint1);
            var newServer = oldServer.With(state: ServerState.Connected);
            var serverArgs = new ServerDescriptionChangedEventArgs(oldServer, newServer);
            serverArgs.OldServerDescription.Should().BeSameAs(oldServer);
            serverArgs.NewServerDescription.Should().BeSameAs(newServer);
            Record.Exception(() => new ServerDescriptionChangedEventArgs(null, newServer)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("oldServerDescription");
            Record.Exception(() => new ServerDescriptionChangedEventArgs(oldServer, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("newServerDescription");
        }

        // ---- ICluster ----

        [Fact]
        public void ICluster_members_should_be_non_null()
        {
            Property(typeof(ICluster), nameof(ICluster.ClusterId)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ICluster), nameof(ICluster.Description)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ICluster), nameof(ICluster.Settings)).ReadState.Should().Be(NullabilityState.NotNull);

            var clusterInternal = typeof(ICluster).Assembly.GetType("MongoDB.Driver.Core.Clusters.IClusterInternal", throwOnError: true);
            Property(clusterInternal, "Servers").ReadState.Should().Be(NullabilityState.NotNull);
            var startSession = clusterInternal.GetMethod("StartSession");
            Param(startSession, 0).WriteState.Should().Be(NullabilityState.Nullable, "a null CoreSessionOptions means the defaults");
            Return(startSession).ReadState.Should().Be(NullabilityState.NotNull);
            Return(clusterInternal.GetMethod("AcquireServerSession")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(clusterInternal.GetMethod("AppendClientMetadata"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "SelectServer", "SelectServerAsync" })
            {
                var method = clusterInternal.GetMethod(name);
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
                Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull, name);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
        }

        // ---- IServerSelector and selectors ----

        public static IEnumerable<object[]> PublicServerSelectorTypes() =>
            new[]
            {
                typeof(CompositeServerSelector),
                typeof(DelegateServerSelector),
                typeof(EndPointServerSelector),
                typeof(LatencyLimitingServerSelector),
                typeof(RandomServerSelector),
                typeof(ReadPreferenceServerSelector)
            }
            .Select(type => new object[] { type });

        [Fact]
        public void IServerSelector_SelectServers_should_take_and_return_non_null()
        {
            var method = Method(typeof(IServerSelector), nameof(IServerSelector.SelectServers), typeof(ClusterDescription), typeof(IEnumerable<ServerDescription>));
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            Return(method).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            var exported = typeof(IServerSelector).Assembly.GetExportedTypes().Where(t => typeof(IServerSelector).IsAssignableFrom(t) && t.IsClass);
            exported.Should().BeEquivalentTo(PublicServerSelectorTypes().Select(row => (Type)row[0]));
        }

        [Theory]
        [MemberData(nameof(PublicServerSelectorTypes))]
        public void Server_selector_members_should_be_non_null(Type type)
        {
            var selectServers = Method(type, nameof(IServerSelector.SelectServers), typeof(ClusterDescription), typeof(IEnumerable<ServerDescription>));
            Param(selectServers, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(selectServers, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(selectServers).ReadState.Should().Be(NullabilityState.NotNull);
            Return(selectServers).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(object.ToString), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);

            foreach (var ctor in type.GetConstructors())
            {
                foreach (var parameter in ctor.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    var info = __context.Create(parameter);
                    info.WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}({parameter.Name})");
                    foreach (var typeArgument in info.GenericTypeArguments)
                    {
                        typeArgument.WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}({parameter.Name}) type argument");
                    }
                }
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Where(p => !p.PropertyType.IsValueType))
            {
                __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{property.Name}");
            }
        }

        [Fact]
        public void Server_selectors_should_guard_their_constructor_arguments()
        {
            Record.Exception(() => new CompositeServerSelector(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("selectors");
            Record.Exception(() => new DelegateServerSelector(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("selector");
            Record.Exception(() => new EndPointServerSelector(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("endPoint");
            Record.Exception(() => new ReadPreferenceServerSelector(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("readPreference");
            Record.Exception(() => new LatencyLimitingServerSelector(TimeSpan.FromSeconds(-1))).Should().BeOfType<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void Server_selectors_should_return_non_null_sequences()
        {
            var primary = CreateServerDescription(__endPoint1, ServerType.ReplicaSetPrimary, averageRoundTripTime: TimeSpan.FromMilliseconds(1));
            var untaggedSecondary = CreateServerDescription(__endPoint2, ServerType.ReplicaSetSecondary, averageRoundTripTime: TimeSpan.FromMilliseconds(100));
            var taggedSecondary = CreateServerDescription(__endPoint3, ServerType.ReplicaSetSecondary, tags: new TagSet(new[] { new Tag("dc", "east") }), averageRoundTripTime: TimeSpan.FromMilliseconds(2));
            var servers = new[] { primary, untaggedSecondary, taggedSecondary };
            var cluster = CreateClusterDescription(ClusterType.ReplicaSet, servers);
            var noServers = Enumerable.Empty<ServerDescription>();

            new EndPointServerSelector(__endPoint2).EndPoint.Should().BeSameAs(__endPoint2);
            new EndPointServerSelector(__endPoint2).SelectServers(cluster, servers).Should().Equal(untaggedSecondary);
            new EndPointServerSelector(new DnsEndPoint("other", 1)).SelectServers(cluster, servers).Should().BeEmpty();

            ReadPreferenceServerSelector.Primary.Should().NotBeNull();
            ReadPreferenceServerSelector.Primary.SelectServers(cluster, servers).Should().Equal(primary);
            ReadPreferenceServerSelector.Primary.SelectServers(CreateClusterDescription(ClusterType.Unknown), noServers).Should().BeEmpty();
            // a server with no tags (Tags == null) matches only an empty tag set
            new ReadPreferenceServerSelector(new ReadPreference(ReadPreferenceMode.Secondary, new[] { new TagSet() })).SelectServers(cluster, servers).Should().BeEquivalentTo(new[] { untaggedSecondary, taggedSecondary });
            new ReadPreferenceServerSelector(new ReadPreference(ReadPreferenceMode.Secondary, new[] { new TagSet(new[] { new Tag("dc", "east") }) })).SelectServers(cluster, servers).Should().Equal(taggedSecondary);
            new ReadPreferenceServerSelector(new ReadPreference(ReadPreferenceMode.Secondary, new[] { new TagSet(new[] { new Tag("dc", "west") }) })).SelectServers(cluster, servers).Should().BeEmpty();

            new LatencyLimitingServerSelector().SelectServers(cluster, servers).Should().BeEquivalentTo(new[] { primary, taggedSecondary });
            new LatencyLimitingServerSelector(Timeout.InfiniteTimeSpan).SelectServers(cluster, servers).Should().BeSameAs(servers);
            new LatencyLimitingServerSelector().SelectServers(cluster, noServers).Should().BeEmpty();

            servers.Should().Contain(new RandomServerSelector().SelectServers(cluster, servers).Should().ContainSingle().Subject);
            new RandomServerSelector().SelectServers(cluster, noServers).Should().BeEmpty();

            new DelegateServerSelector((c, s) => s.Take(1)).SelectServers(cluster, servers).Should().Equal(primary);

            var composite = new CompositeServerSelector(new IServerSelector[] { new EndPointServerSelector(__endPoint3), new RandomServerSelector() });
            composite.SelectServers(cluster, servers).Should().Equal(taggedSecondary);
            new CompositeServerSelector(Enumerable.Empty<IServerSelector>()).SelectServers(cluster, servers).Should().BeSameAs(servers);
            composite.ToString().Should().Contain("EndPointServerSelector");

            foreach (var selector in new IServerSelector[] { composite, new DelegateServerSelector((c, s) => s), new EndPointServerSelector(__endPoint1), new LatencyLimitingServerSelector(), new RandomServerSelector(), ReadPreferenceServerSelector.Primary })
            {
                selector.ToString().Should().NotBeNullOrEmpty();
            }
        }

        [Fact]
        public void Internal_server_selectors_should_return_non_null_sequences()
        {
            var primary = CreateServerDescription(__endPoint1, ServerType.ReplicaSetPrimary);
            var secondary = CreateServerDescription(__endPoint2, ServerType.ReplicaSetSecondary);
            var servers = new[] { primary, secondary };
            var cluster = CreateClusterDescription(ClusterType.ReplicaSet, servers);

            WritableServerSelector.Instance.SelectServers(cluster, servers).Should().Equal(primary);
            WritableServerSelector.Instance.SelectServers(cluster, Enumerable.Empty<ServerDescription>()).Should().BeEmpty();

            var deprioritized = new DeprioritizedServersServerSelector(new[] { primary }, new RandomServerSelector());
            deprioritized.SelectServers(cluster, servers).Should().NotBeNull();
            deprioritized.SelectServers(cluster, Enumerable.Empty<ServerDescription>()).Should().BeEmpty();
        }

        // ---- ConnectionId ----

        private static readonly ServerId __serverId = new ServerId(__clusterId, __endPoint1);

        [Fact]
        public void ConnectionId_should_guard_its_server_id_and_accept_null_in_equality_members()
        {
            Param(Constructor(typeof(ConnectionId), typeof(ServerId)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(ConnectionId), typeof(ServerId), typeof(long)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ConnectionId), nameof(ConnectionId.ServerId)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsMembersAcceptNull(typeof(ConnectionId));
            Param(Method(typeof(ConnectionId), nameof(ConnectionId.StructurallyEquals), typeof(ConnectionId)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(typeof(ConnectionId), nameof(ConnectionId.WithServerValue), typeof(long))).ReadState.Should().Be(NullabilityState.NotNull);

            Record.Exception(() => new ConnectionId(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("serverId");
            Record.Exception(() => new ConnectionId(null, 1)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("serverId");

            var connectionId = new ConnectionId(__serverId, 10);
            var withServerValue = connectionId.WithServerValue(42);
            connectionId.Equals((object)null).Should().BeFalse();
            connectionId.Equals((ConnectionId)null).Should().BeFalse();
            connectionId.StructurallyEquals(null).Should().BeFalse();
            connectionId.Equals(withServerValue).Should().BeTrue("Equals ignores the server value");
            connectionId.StructurallyEquals(withServerValue).Should().BeFalse();
            connectionId.LongServerValue.Should().NotHaveValue();
            withServerValue.LongServerValue.Should().Be(42);
            withServerValue.ServerId.Should().BeSameAs(__serverId);
            connectionId.ToString().Should().Contain("LocalValue : 10").And.NotContain("ServerValue");
            withServerValue.ToString().Should().Contain("ServerValue : \"42\"");
        }

        // ---- ConnectionDescription ----

        [Fact]
        public void ConnectionDescription_should_guard_its_members_and_accept_null_in_equality_members()
        {
            var ctor = Constructor(typeof(ConnectionDescription), typeof(ConnectionId), typeof(HelloResult));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ConnectionDescription), nameof(ConnectionDescription.AvailableCompressors)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ConnectionDescription), nameof(ConnectionDescription.ConnectionId)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(ConnectionDescription), nameof(ConnectionDescription.HelloResult)).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(ConnectionDescription), nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(typeof(ConnectionDescription), nameof(object.Equals), typeof(ConnectionDescription)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var withConnectionId = Method(typeof(ConnectionDescription), nameof(ConnectionDescription.WithConnectionId), typeof(ConnectionId));
            Param(withConnectionId, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withConnectionId).ReadState.Should().Be(NullabilityState.NotNull);

            var connectionId = new ConnectionId(__serverId, 1);
            var helloResult = new HelloResult(BsonDocument.Parse("{ ok : 1, maxWireVersion : 25, maxBsonObjectSize : 1000, compression : ['zlib'], serviceId : ObjectId('0123456789abcdef01234567') }"));
            Record.Exception(() => new ConnectionDescription(null, helloResult)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("connectionId");
            Record.Exception(() => new ConnectionDescription(connectionId, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("helloResult");

            var description = new ConnectionDescription(connectionId, helloResult);
            description.AvailableCompressors.Should().Equal(CompressorType.Zlib);
            description.MaxDocumentSize.Should().Be(1000);
            description.MaxWireVersion.Should().Be(25);
            description.ServiceId.Should().Be(ObjectId.Parse("0123456789abcdef01234567"));
            new ConnectionDescription(connectionId, new HelloResult(new BsonDocument("ok", 1))).ServiceId.Should().BeNull();
            description.Equals((object)null).Should().BeFalse();
            description.Equals((ConnectionDescription)null).Should().BeFalse();
            description.Equals(new ConnectionDescription(connectionId, new HelloResult(helloResult.Wrapped))).Should().BeTrue();

            description.WithConnectionId(connectionId).Should().BeSameAs(description);
            var changed = description.WithConnectionId(connectionId.WithServerValue(7));
            changed.Should().NotBeSameAs(description);
            changed.ConnectionId.LongServerValue.Should().Be(7);
            changed.HelloResult.Should().BeSameAs(helloResult);
            // a null connection id reaches the constructor guard
            Record.Exception(() => description.WithConnectionId(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("connectionId");
        }

        // ---- HelloResult ----

        [Fact]
        public void HelloResult_optional_members_should_be_nullable()
        {
            var type = typeof(HelloResult);
            Param(Constructor(type, typeof(BsonDocument)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(HelloResult.Wrapped)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(HelloResult.Compressions)).ReadState.Should().Be(NullabilityState.NotNull);
            var saslSupportedMechs = Property(type, nameof(HelloResult.SaslSupportedMechs));
            saslSupportedMechs.ReadState.Should().Be(NullabilityState.NotNull);
            saslSupportedMechs.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            foreach (var name in new[] { nameof(HelloResult.ElectionId), nameof(HelloResult.Me), nameof(HelloResult.SpeculativeAuthenticate), nameof(HelloResult.Tags), nameof(HelloResult.TopologyVersion) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, $"HelloResult.{name} is null when the element is absent");
            }

            Return(Method(type, nameof(HelloResult.GetReplicaSetConfig), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.Nullable, "null for a server that is not a replica set member");
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, nameof(object.Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void HelloResult_should_guard_its_document_and_accept_null_in_equality_members()
        {
            Record.Exception(() => new HelloResult(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("wrapped");

            var document = new BsonDocument("ok", 1);
            var helloResult = new HelloResult(document);
            helloResult.Wrapped.Should().BeSameAs(document);
            helloResult.Equals((object)null).Should().BeFalse();
            helloResult.Equals((HelloResult)null).Should().BeFalse();
            helloResult.Equals(new HelloResult(new BsonDocument("ok", 1))).Should().BeTrue();
        }

        [Fact]
        public void HelloResult_should_read_a_replica_set_primary_response()
        {
            var electionId = ObjectId.Parse("7fffffff0000000000000001");
            var processId = ObjectId.Parse("0123456789abcdef01234567");
            var helloResult = new HelloResult(new BsonDocument
            {
                { "isWritablePrimary", true },
                { "topologyVersion", new BsonDocument { { "processId", processId }, { "counter", 6L } } },
                { "hosts", new BsonArray { "localhost:27017", "localhost:27018" } },
                { "passives", new BsonArray { "localhost:27019" } },
                { "arbiters", new BsonArray { "localhost:27020" } },
                { "setName", "rs0" },
                { "setVersion", 3 },
                { "secondary", false },
                { "primary", "localhost:27017" },
                { "tags", new BsonDocument("dc", "east") },
                { "me", "localhost:27017" },
                { "electionId", electionId },
                { "lastWrite", new BsonDocument("lastWriteDate", new BsonDateTime(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc))) },
                { "maxBsonObjectSize", 16777216 },
                { "maxMessageSizeBytes", 48000000 },
                { "maxWriteBatchSize", 100000 },
                { "logicalSessionTimeoutMinutes", 30 },
                { "connectionId", 12 },
                { "minWireVersion", 0 },
                { "maxWireVersion", 25 },
                { "compression", new BsonArray { "zlib", "snappy" } },
                { "saslSupportedMechs", new BsonArray { "SCRAM-SHA-1", "SCRAM-SHA-256" } },
                { "speculativeAuthenticate", new BsonDocument { { "conversationId", 1 }, { "done", false }, { "payload", new BsonBinaryData(new byte[] { 1, 2 }) } } },
                { "helloOk", true },
                { "ok", 1.0 }
            });

            helloResult.ServerType.Should().Be(ServerType.ReplicaSetPrimary);
            helloResult.IsReplicaSetMember.Should().BeTrue();
            helloResult.ElectionId.Should().Be(new ElectionId(electionId));
            helloResult.Me.Should().Be(new DnsEndPoint("localhost", 27017));
            helloResult.Tags.Should().Be(new TagSet(new[] { new Tag("dc", "east") }));
            helloResult.TopologyVersion.Should().Be(new TopologyVersion(processId, 6));
            helloResult.SpeculativeAuthenticate.Should().NotBeNull();
            helloResult.SpeculativeAuthenticate["conversationId"].AsInt32.Should().Be(1);
            helloResult.HasSaslSupportedMechs.Should().BeTrue();
            helloResult.SaslSupportedMechs.Should().Equal("SCRAM-SHA-1", "SCRAM-SHA-256");
            helloResult.Compressions.Should().Equal(CompressorType.Zlib, CompressorType.Snappy);
            helloResult.ConnectionIdServerValue.Should().Be(12);
            helloResult.LogicalSessionTimeout.Should().Be(TimeSpan.FromMinutes(30));
            helloResult.LastWriteTimestamp.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            helloResult.MaxBatchCount.Should().Be(100000);
            helloResult.HelloOk.Should().BeTrue();
            helloResult.ServiceId.Should().BeNull();

            var replicaSetConfig = helloResult.GetReplicaSetConfig();
            replicaSetConfig.Should().NotBeNull();
            replicaSetConfig.Name.Should().Be("rs0");
            replicaSetConfig.Primary.Should().Be(new DnsEndPoint("localhost", 27017));
            replicaSetConfig.Version.Should().Be(3);
            replicaSetConfig.Members.Should().Equal(
                new DnsEndPoint("localhost", 27017),
                new DnsEndPoint("localhost", 27018),
                new DnsEndPoint("localhost", 27019),
                new DnsEndPoint("localhost", 27020));
        }

        [Fact]
        public void HelloResult_should_return_null_for_absent_optional_members_of_a_replica_set_secondary_without_primary()
        {
            var helloResult = new HelloResult(BsonDocument.Parse("{ ok : 1, setName : 'rs0', secondary : true, hosts : ['localhost:27017'], minWireVersion : 0, maxWireVersion : 25 }"));

            helloResult.ServerType.Should().Be(ServerType.ReplicaSetSecondary);
            helloResult.ElectionId.Should().BeNull();
            helloResult.Me.Should().BeNull();
            helloResult.Tags.Should().BeNull();
            helloResult.TopologyVersion.Should().BeNull();
            var replicaSetConfig = helloResult.GetReplicaSetConfig();
            replicaSetConfig.Should().NotBeNull();
            replicaSetConfig.Primary.Should().BeNull("there is no primary element");
            replicaSetConfig.Version.Should().NotHaveValue();
            replicaSetConfig.Members.Should().Equal(new DnsEndPoint("localhost", 27017));
        }

        [Fact]
        public void HelloResult_should_return_null_or_empty_for_absent_optional_members_of_a_mongos_response()
        {
            var helloResult = new HelloResult(BsonDocument.Parse("{ isWritablePrimary : true, msg : 'isdbgrid', maxBsonObjectSize : 16777216, localTime : ISODate('2026-01-01T00:00:00Z'), maxWireVersion : 25, minWireVersion : 0, ok : 1 }"));

            helloResult.ServerType.Should().Be(ServerType.ShardRouter);
            helloResult.IsReplicaSetMember.Should().BeFalse();
            helloResult.GetReplicaSetConfig().Should().BeNull("a mongos is not a replica set member");
            helloResult.ElectionId.Should().BeNull();
            helloResult.Me.Should().BeNull();
            helloResult.Tags.Should().BeNull();
            helloResult.TopologyVersion.Should().BeNull();
            helloResult.SpeculativeAuthenticate.Should().BeNull();
            helloResult.ServiceId.Should().BeNull();
            helloResult.HasSaslSupportedMechs.Should().BeFalse();
            helloResult.SaslSupportedMechs.Should().BeEmpty();
            helloResult.Compressions.Should().BeEmpty();
            helloResult.ConnectionIdServerValue.Should().NotHaveValue();
            helloResult.LastWriteTimestamp.Should().NotHaveValue();
            helloResult.LogicalSessionTimeout.Should().NotHaveValue();
        }

        [Fact]
        public void HelloResult_should_read_standalone_and_load_balanced_responses()
        {
            var standalone = new HelloResult(BsonDocument.Parse("{ isWritablePrimary : true, topologyVersion : { processId : ObjectId('0123456789abcdef01234567') }, logicalSessionTimeoutMinutes : null, maxWireVersion : 25, ok : 1 }"));
            standalone.ServerType.Should().Be(ServerType.Standalone);
            standalone.GetReplicaSetConfig().Should().BeNull();
            standalone.TopologyVersion.Should().BeNull("an incomplete topologyVersion document (no counter) gives null");
            standalone.LogicalSessionTimeout.Should().NotHaveValue();

            var speculativeOnFailedReply = new HelloResult(BsonDocument.Parse("{ ok : 0, speculativeAuthenticate : { done : true } }"));
            speculativeOnFailedReply.ServerType.Should().Be(ServerType.Unknown);
            speculativeOnFailedReply.SpeculativeAuthenticate.Should().BeNull("speculativeAuthenticate is ignored unless ok is 1");

            var loadBalanced = new HelloResult(BsonDocument.Parse("{ isWritablePrimary : true, serviceId : ObjectId('0123456789abcdef01234567'), maxWireVersion : 25, ok : 1 }"));
            loadBalanced.ServerType.Should().Be(ServerType.LoadBalanced);
            loadBalanced.ServiceId.Should().Be(ObjectId.Parse("0123456789abcdef01234567"));
            loadBalanced.GetReplicaSetConfig().Should().BeNull();
        }

        // ---- IStreamFactory, SslStreamFactory ----

        [Fact]
        public void IStreamFactory_members_should_be_non_null()
        {
            foreach (var type in new[] { typeof(IStreamFactory), typeof(SslStreamFactory) })
            {
                var createStream = Method(type, nameof(IStreamFactory.CreateStream), typeof(EndPoint), typeof(CancellationToken));
                Param(createStream, 0).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}.CreateStream(endPoint)");
                Return(createStream).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.CreateStream");
                var createStreamAsync = Method(type, nameof(IStreamFactory.CreateStreamAsync), typeof(EndPoint), typeof(CancellationToken));
                Param(createStreamAsync, 0).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}.CreateStreamAsync(endPoint)");
                Return(createStreamAsync).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.CreateStreamAsync");
                Return(createStreamAsync).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.CreateStreamAsync result");
            }

            var ctor = Constructor(typeof(SslStreamFactory), typeof(SslStreamSettings), typeof(IStreamFactory));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void SslStreamFactory_should_guard_its_constructor_arguments()
        {
            var wrapped = new ThrowingStreamFactory();
            Record.Exception(() => new SslStreamFactory(null, wrapped)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("settings");
            Record.Exception(() => new SslStreamFactory(new SslStreamSettings(), null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("wrapped");

            // no sockets: the wrapped factory's exception propagates unchanged
            var factory = new SslStreamFactory(new SslStreamSettings(), wrapped);
            Record.Exception(() => factory.CreateStream(__endPoint1, CancellationToken.None)).Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("no sockets");
        }

        private sealed class ThrowingStreamFactory : IStreamFactory
        {
            public Stream CreateStream(EndPoint endPoint, CancellationToken cancellationToken) => throw new InvalidOperationException("no sockets");

            public Task<Stream> CreateStreamAsync(EndPoint endPoint, CancellationToken cancellationToken) => throw new InvalidOperationException("no sockets");
        }

        // ---- Socks5AuthenticationSettings, Socks5ProxySettings ----

        [Fact]
        public void Socks5AuthenticationSettings_members_should_be_non_null()
        {
            var type = typeof(Socks5AuthenticationSettings);
            Property(type, nameof(Socks5AuthenticationSettings.None)).ReadState.Should().Be(NullabilityState.NotNull);
            var usernamePassword = Method(type, nameof(Socks5AuthenticationSettings.UsernamePassword), typeof(string), typeof(string));
            Param(usernamePassword, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(usernamePassword, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(usernamePassword).ReadState.Should().Be(NullabilityState.NotNull);

            var usernamePasswordType = type.GetNestedType("UsernamePasswordAuthenticationSettings", BindingFlags.NonPublic);
            Property(usernamePasswordType, "Username").ReadState.Should().Be(NullabilityState.NotNull);
            Property(usernamePasswordType, "Password").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var nested in new[] { usernamePasswordType, type.GetNestedType("NoAuthenticationSettings", BindingFlags.NonPublic) })
            {
                Param(Method(nested, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, $"{nested.Name}.Equals(object)");
            }

            Record.Exception(() => Socks5AuthenticationSettings.UsernamePassword(null, "p")).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("username");
            Record.Exception(() => Socks5AuthenticationSettings.UsernamePassword("u", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("password");
            Record.Exception(() => Socks5AuthenticationSettings.UsernamePassword("u", "")).Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("password");

            Socks5AuthenticationSettings.None.Equals(null).Should().BeFalse();
            Socks5AuthenticationSettings.None.Equals(Socks5AuthenticationSettings.None).Should().BeTrue();
            var credentials = Socks5AuthenticationSettings.UsernamePassword("u", "p");
            credentials.Equals(null).Should().BeFalse();
            credentials.Equals(Socks5AuthenticationSettings.UsernamePassword("u", "p")).Should().BeTrue();
            credentials.Equals(Socks5AuthenticationSettings.None).Should().BeFalse();
        }

        [Fact]
        public void Socks5ProxySettings_should_guard_host_and_authentication_and_Create_should_accept_null_credentials()
        {
            var type = typeof(Socks5ProxySettings);
            Property(type, nameof(Socks5ProxySettings.Host)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(Socks5ProxySettings.Authentication)).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var ctor in type.GetConstructors())
            {
                foreach (var parameter in ctor.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"Socks5ProxySettings({parameter.Name})");
                }
            }
            Param(Method(type, nameof(object.Equals), typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(object.ToString), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);

            var create = Method(type, "Create", typeof(string), typeof(int?), typeof(string), typeof(string));
            Param(create, 0).WriteState.Should().Be(NullabilityState.NotNull, "host reaches the constructor guard");
            Param(create, 2).WriteState.Should().Be(NullabilityState.Nullable, "a connection string may have no proxy username");
            Param(create, 3).WriteState.Should().Be(NullabilityState.Nullable, "a connection string may have no proxy password");
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);

            Socks5ProxySettings Create(string host, int? port, string username, string password) =>
                (Socks5ProxySettings)create.Invoke(null, new object[] { host, port, username, password });

            var noCredentials = Create("proxy", null, null, null);
            noCredentials.Host.Should().Be("proxy");
            noCredentials.Port.Should().Be(1080);
            noCredentials.Authentication.Should().BeSameAs(Socks5AuthenticationSettings.None);
            Create("proxy", 1081, "", "").Authentication.Should().BeSameAs(Socks5AuthenticationSettings.None);
            Create("proxy", 1081, "u", "p").Authentication.Should().Be(Socks5AuthenticationSettings.UsernamePassword("u", "p"));
            Record.Exception(() => Create("proxy", null, "u", null)).Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<ArgumentException>();
            Record.Exception(() => Create("proxy", null, null, "p")).Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<ArgumentException>();
            Record.Exception(() => Create(null, null, null, null)).Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("host");

            Record.Exception(() => new Socks5ProxySettings(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("host");
            Record.Exception(() => new Socks5ProxySettings("proxy", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("authentication");

            var settings = new Socks5ProxySettings("proxy", 1081, Socks5AuthenticationSettings.UsernamePassword("u", "p"));
            settings.Equals(null).Should().BeFalse();
            settings.Equals(new Socks5ProxySettings("proxy", 1081, Socks5AuthenticationSettings.UsernamePassword("u", "p"))).Should().BeTrue();
            settings.ToString().Should().Be("{ Host : proxy, Port : 1081, Authentication : UsernamePassword }");
            noCredentials.ToString().Should().Be("{ Host : proxy, Port : 1080, Authentication : None }");
        }

        // ---- ICoreSession family (Core/Bindings) ----

        private static readonly Type[] __coreSessionTypes =
            { typeof(ICoreSession), typeof(ICoreSessionHandle), typeof(CoreSession), typeof(WrappingCoreSession), typeof(CoreSessionHandle), typeof(NoCoreSession) };

        private static NullabilityInfo SessionProperty(Type type, string name)
        {
            // interface properties are declared on ICoreSession, not on the derived ICoreSessionHandle interface
            var declaringType = type == typeof(ICoreSessionHandle) ? typeof(ICoreSession) : type;
            return Property(declaringType, name);
        }

        private static MethodInfo SessionMethod(Type type, string name, params Type[] parameterTypes)
        {
            var declaringType = type == typeof(ICoreSessionHandle) ? typeof(ICoreSession) : type;
            return Method(declaringType, name, parameterTypes);
        }

        [Theory]
        [InlineData(nameof(ICoreSession.ClusterTime))]
        [InlineData(nameof(ICoreSession.CurrentTransaction))]
        [InlineData(nameof(ICoreSession.Id))]
        [InlineData(nameof(ICoreSession.OperationTime))]
        [InlineData(nameof(ICoreSession.SnapshotTime))]
        public void ICoreSession_optional_properties_should_be_nullable_on_the_interface_and_every_public_implementer(string name)
        {
            foreach (var type in __coreSessionTypes)
            {
                SessionProperty(type, name).ReadState.Should().Be(NullabilityState.Nullable, $"{type.Name}.{name}");
            }
        }

        [Fact]
        public void ICoreSession_ServerSession_should_be_non_null_and_Options_nullable_except_on_CoreSession()
        {
            foreach (var type in __coreSessionTypes)
            {
                SessionProperty(type, nameof(ICoreSession.ServerSession)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.ServerSession");
                var expectedOptions = type == typeof(CoreSession) ? NullabilityState.NotNull : NullabilityState.Nullable;
                SessionProperty(type, nameof(ICoreSession.Options)).ReadState.Should().Be(expectedOptions, $"{type.Name}.Options (NoCoreSession returns null)");
            }
        }

        [Fact]
        public void ICoreSession_method_parameters_should_have_the_expected_nullability()
        {
            foreach (var type in __coreSessionTypes)
            {
                Param(SessionMethod(type, nameof(ICoreSession.AdvanceClusterTime), typeof(BsonDocument)), 0).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}.AdvanceClusterTime");
                Param(SessionMethod(type, nameof(ICoreSession.AdvanceOperationTime), typeof(BsonTimestamp)), 0).WriteState.Should().Be(NullabilityState.NotNull, $"{type.Name}.AdvanceOperationTime");
                Param(SessionMethod(type, nameof(ICoreSession.StartTransaction), typeof(TransactionOptions)), 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.StartTransaction");
                Param(SessionMethod(type, nameof(ICoreSession.SetSnapshotTimeIfNeeded), typeof(BsonTimestamp)), 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.SetSnapshotTimeIfNeeded");
            }

            foreach (var type in new[] { typeof(ICoreSessionHandle), typeof(CoreSessionHandle) })
            {
                Return(Method(type, nameof(ICoreSessionHandle.Fork), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.Fork");
            }
        }

        [Fact]
        public void ICoreSession_IsInTransaction_should_promise_a_non_null_CurrentTransaction_when_true()
        {
            var attribute = typeof(ICoreSession).GetProperty(nameof(ICoreSession.IsInTransaction)).GetCustomAttribute<MemberNotNullWhenAttribute>();
            attribute.Should().NotBeNull();
            attribute.ReturnValue.Should().BeTrue();
            attribute.Members.Should().Equal(nameof(ICoreSession.CurrentTransaction));
        }

        [Fact]
        public void ICoreServerSession_Id_should_be_nullable()
        {
            Property(typeof(ICoreServerSession), nameof(ICoreServerSession.Id)).ReadState.Should().Be(NullabilityState.Nullable, "NoCoreServerSession returns null");
            NoCoreSession.Instance.ServerSession.Id.Should().BeNull();
            new CoreServerSession().Id.Should().NotBeNull();
        }

        [Fact]
        public void Core_session_implementer_specific_members_should_be_non_null()
        {
            Property(typeof(CoreSession), nameof(CoreSession.Cluster)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(NoCoreSession), nameof(NoCoreSession.Instance)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(typeof(NoCoreSession), nameof(NoCoreSession.NewHandle), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(WrappingCoreSession), nameof(WrappingCoreSession.Wrapped)).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(WrappingCoreSession), typeof(ICoreSession), typeof(bool)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(CoreSessionHandle), typeof(ICoreSession)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            Record.Exception(() => new CoreSessionHandle((ICoreSession)null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("session");
        }

        [Fact]
        public void NoCoreSession_should_return_null_for_its_optional_members_and_throw_for_transactions()
        {
            var subject = NoCoreSession.Instance;

            subject.ClusterTime.Should().BeNull();
            subject.CurrentTransaction.Should().BeNull();
            subject.Id.Should().BeNull();
            subject.OperationTime.Should().BeNull();
            subject.Options.Should().BeNull();
            subject.SnapshotTime.Should().BeNull();
            subject.ServerSession.Should().NotBeNull();
            subject.IsInTransaction.Should().BeFalse();
            subject.AdvanceTransactionNumber().Should().Be(-1);

            // accepted silently (no-ops), unchanged
            subject.AdvanceClusterTime(null);
            subject.AdvanceOperationTime(null);
            subject.SetSnapshotTimeIfNeeded(null);
            subject.ClusterTime.Should().BeNull();

            Record.Exception(() => subject.StartTransaction(null)).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => subject.AbortTransaction()).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => subject.CommitTransaction()).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => { subject.AbortTransactionAsync(); }) /* throws synchronously */.Should().BeOfType<NotSupportedException>();
            Record.Exception(() => { subject.CommitTransactionAsync(); }).Should().BeOfType<NotSupportedException>();
        }

        [Fact]
        public void CoreSessionHandle_should_forward_nulls_and_count_references_before_disposing_the_session()
        {
            var session = new Mock<ICoreSession>();
            session.SetupGet(s => s.ServerSession).Returns(NoCoreSession.Instance.ServerSession);
            var handle = new CoreSessionHandle(session.Object);

            handle.ClusterTime.Should().BeNull();
            handle.CurrentTransaction.Should().BeNull();
            handle.Id.Should().BeNull();
            handle.Options.Should().BeNull();
            handle.Wrapped.Should().NotBeNull();

            var fork = handle.Fork();
            fork.Should().NotBeNull();
            handle.Dispose();
            session.Verify(s => s.Dispose(), Times.Never);
            fork.ServerSession.Should().BeSameAs(NoCoreSession.Instance.ServerSession);
            Record.Exception(() => handle.Wrapped).Should().BeOfType<ObjectDisposedException>();
            fork.Dispose();
            session.Verify(s => s.Dispose(), Times.Once);

            using var noCoreSessionHandle = NoCoreSession.NewHandle();
            noCoreSessionHandle.Options.Should().BeNull();
            noCoreSessionHandle.Id.Should().BeNull();
        }

        [Fact]
        public void CoreSessionOptions_optional_members_should_be_nullable_and_default_to_null()
        {
            var type = typeof(CoreSessionOptions);
            Property(type, nameof(CoreSessionOptions.DefaultTransactionOptions)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(CoreSessionOptions.SnapshotTime)).ReadState.Should().Be(NullabilityState.Nullable);
            var ctor5 = Constructor(type, typeof(bool), typeof(bool), typeof(TransactionOptions), typeof(bool), typeof(BsonTimestamp));
            Param(ctor5, 2).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor5, 4).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Constructor(type, typeof(bool), typeof(bool), typeof(TransactionOptions), typeof(bool)), 2).WriteState.Should().Be(NullabilityState.Nullable);

            var defaults = new CoreSessionOptions();
            defaults.DefaultTransactionOptions.Should().BeNull();
            defaults.SnapshotTime.Should().BeNull();
            defaults.IsCausallyConsistent.Should().BeFalse();
            defaults.IsImplicit.Should().BeFalse();
            defaults.IsSnapshot.Should().BeFalse();

            var transactionOptions = new TransactionOptions(writeConcern: WriteConcern.WMajority);
            var snapshotTime = new BsonTimestamp(1, 2);
            var options = new CoreSessionOptions(isCausallyConsistent: true, isImplicit: true, defaultTransactionOptions: transactionOptions, isSnapshot: true, snapshotTime: snapshotTime);
            options.DefaultTransactionOptions.Should().BeSameAs(transactionOptions);
            options.SnapshotTime.Should().BeSameAs(snapshotTime);
            new CoreSessionOptions(false, false, null, false).DefaultTransactionOptions.Should().BeNull();
        }

        [Fact]
        public void CoreTransaction_members_should_have_the_expected_nullability()
        {
            var type = typeof(CoreTransaction);
            Param(Constructor(type, typeof(long), typeof(TransactionOptions)), 1).WriteState.Should().Be(NullabilityState.NotNull, "CoreSession always passes effective options");
            Property(type, nameof(CoreTransaction.TransactionOptions)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(CoreTransaction.RecoveryToken)).ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { "PinnedChannel", "PinnedServer", "OperationContext", "TransactionActivity" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, $"internal CoreTransaction.{name}");
            }
            Param(Method(type, "PinChannel", typeof(IChannelHandle)), 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void CoreTransaction_should_start_empty_with_no_recovery_token_and_follow_its_state_machine()
        {
            var transactionOptions = new TransactionOptions();
            var subject = new CoreTransaction(5, transactionOptions);

            subject.TransactionNumber.Should().Be(5);
            subject.TransactionOptions.Should().BeSameAs(transactionOptions);
            subject.State.Should().Be(CoreTransactionState.Starting);
            subject.IsEmpty.Should().BeTrue();
            subject.RecoveryToken.Should().BeNull();
            subject.PinnedChannel.Should().BeNull();
            subject.PinnedServer.Should().BeNull();
            subject.OperationContext.Should().BeNull();
            subject.TransactionActivity.Should().BeNull();

            subject.SetState(CoreTransactionState.InProgress);
            subject.IsEmpty.Should().BeFalse();
            subject.SetState(CoreTransactionState.Committed);
            subject.State.Should().Be(CoreTransactionState.Committed);
            subject.IsEmpty.Should().BeFalse();
            subject.ResetState();
            subject.State.Should().Be(CoreTransactionState.Starting);
            subject.IsEmpty.Should().BeTrue();

            var recoveryToken = new BsonDocument("x", 1);
            subject.RecoveryToken = recoveryToken;
            subject.RecoveryToken.Should().BeSameAs(recoveryToken);

            var channel = new Mock<IChannelHandle>();
            subject.PinChannel(channel.Object);
            subject.PinnedServer = new Mock<IServer>().Object;
            subject.PinnedChannel.Should().BeSameAs(channel.Object);
            subject.UnpinAll();
            subject.PinnedChannel.Should().BeNull();
            subject.PinnedServer.Should().BeNull();
            channel.Verify(c => c.Dispose(), Times.Once);
            subject.EndTransactionActivity();
            subject.TransactionActivity.Should().BeNull();

            // unguarded, unchanged: a null is stored as is (CoreSession never passes one)
            new CoreTransaction(1, null).TransactionOptions.Should().BeNull();
            Enum.GetNames(typeof(CoreTransactionState)).Should().Equal("Starting", "InProgress", "Committed", "Aborted");
        }

        private sealed class FakeCoreServerSession : ICoreServerSession
        {
            private long _transactionNumber;

            public BsonDocument Id { get; } = new BsonDocument("id", 1);
            public bool IsDirty { get; private set; }
            public DateTime? LastUsedAt { get; private set; }
            public int DisposeCount { get; private set; }

            public long AdvanceTransactionNumber() => ++_transactionNumber;
            public void Dispose() => DisposeCount++;
            public void MarkDirty() => IsDirty = true;
            public void WasUsed() => LastUsedAt = DateTime.UtcNow;
        }

        private static CoreSession CreateCoreSession(ICoreServerSession serverSession, CoreSessionOptions options = null)
        {
            var cluster = new Mock<IClusterInternal>();
            cluster.SetupGet(c => c.Description).Returns(CreateClusterDescription(ClusterType.ReplicaSet));
            return new CoreSession(cluster.Object, serverSession, options ?? new CoreSessionOptions());
        }

        [Fact]
        public void CoreSession_should_guard_its_arguments_and_start_with_null_times_and_no_transaction()
        {
            var cluster = new Mock<IClusterInternal>().Object;
            var serverSession = new FakeCoreServerSession();
            Record.Exception(() => new CoreSession(null, serverSession, new CoreSessionOptions())).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("cluster");
            Record.Exception(() => new CoreSession(cluster, serverSession, null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("options");
            Record.Exception(() => new CoreSession(cluster, (ICoreServerSession)null, new CoreSessionOptions())).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("serverSession");
            Record.Exception(() => new CoreSession(cluster, (ICoreServerSessionPool)null, new CoreSessionOptions())).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("serverSessionPool");

            var subject = CreateCoreSession(serverSession);
            subject.Cluster.Should().NotBeNull();
            subject.Options.Should().NotBeNull();
            subject.ServerSession.Should().BeSameAs(serverSession);
            subject.Id.Should().BeSameAs(serverSession.Id);
            subject.ClusterTime.Should().BeNull();
            subject.OperationTime.Should().BeNull();
            subject.SnapshotTime.Should().BeNull();
            subject.CurrentTransaction.Should().BeNull();
            subject.IsInTransaction.Should().BeFalse();

            Record.Exception(() => subject.AdvanceClusterTime(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("newClusterTime");
            Record.Exception(() => subject.AdvanceOperationTime(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("newOperationTime");
            var clusterTime = new BsonDocument("clusterTime", new BsonTimestamp(1, 1));
            subject.AdvanceClusterTime(clusterTime);
            subject.ClusterTime.Should().BeSameAs(clusterTime);
            subject.AdvanceOperationTime(new BsonTimestamp(2, 1));
            subject.OperationTime.Should().Be(new BsonTimestamp(2, 1));

            Record.Exception(() => subject.AbortTransaction()).Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => subject.CommitTransaction()).Should().BeOfType<InvalidOperationException>();
        }

        [Fact]
        public void CoreSession_SetSnapshotTimeIfNeeded_should_accept_null()
        {
            var subject = CreateCoreSession(new FakeCoreServerSession(), new CoreSessionOptions(isSnapshot: true));

            subject.SetSnapshotTimeIfNeeded(null); // operations pass a missing atClusterTime through
            subject.SnapshotTime.Should().BeNull();
            subject.SetSnapshotTimeIfNeeded(new BsonTimestamp(3, 1));
            subject.SnapshotTime.Should().Be(new BsonTimestamp(3, 1));
            subject.SetSnapshotTimeIfNeeded(new BsonTimestamp(4, 1));
            subject.SnapshotTime.Should().Be(new BsonTimestamp(3, 1));
        }

        [Fact]
        public void CoreSession_StartTransaction_with_null_options_should_use_effective_options_and_empty_transactions_should_end_without_a_server()
        {
            var serverSession = new FakeCoreServerSession();
            var subject = CreateCoreSession(serverSession);

            Record.Exception(() => subject.StartTransaction(new TransactionOptions(writeConcern: WriteConcern.Unacknowledged)))
                .Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("Transactions do not support unacknowledged write concerns.");
            subject.CurrentTransaction.Should().BeNull();

            subject.StartTransaction(null);
            subject.IsInTransaction.Should().BeTrue();
            var transaction = subject.CurrentTransaction;
            transaction.Should().NotBeNull();
            transaction.TransactionNumber.Should().Be(2); // the rejected StartTransaction above already advanced the number
            transaction.TransactionOptions.Should().NotBeNull();
            transaction.TransactionOptions.WriteConcern.Should().NotBeNull();
            transaction.RecoveryToken.Should().BeNull();
            Record.Exception(() => subject.StartTransaction()).Should().BeOfType<InvalidOperationException>();

            subject.CommitTransaction(); // empty: no command is sent
            transaction.State.Should().Be(CoreTransactionState.Committed);
            subject.IsInTransaction.Should().BeFalse();
            subject.AboutToSendCommand();
            subject.CurrentTransaction.Should().BeNull();

            subject.StartTransaction(new TransactionOptions(writeConcern: WriteConcern.WMajority));
            subject.CurrentTransaction.TransactionNumber.Should().Be(3);
            subject.AbortTransaction(); // empty: no command is sent
            subject.CurrentTransaction.State.Should().Be(CoreTransactionState.Aborted);
            subject.AboutToSendCommand();
            subject.CurrentTransaction.Should().BeNull();

            subject.StartTransaction();
            subject.Dispose(); // aborts the (empty) transaction and disposes the server session
            subject.CurrentTransaction.State.Should().Be(CoreTransactionState.Aborted);
            serverSession.DisposeCount.Should().Be(1);
            subject.Dispose();
            serverSession.DisposeCount.Should().Be(1);
        }

        // ---- Task 4: operation, wire protocol and authentication public types ----

        private static readonly Type __bulkUnmixedBaseType = typeof(BulkUnmixedWriteOperationBase<InsertRequest>);

        [Fact]
        public void BulkUnmixedWriteOperationBase_members_should_have_the_expected_nullability()
        {
            var type = __bulkUnmixedBaseType;
            Property(type, nameof(BulkInsertOperation.Comment)).ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var name in new[] { nameof(BulkInsertOperation.CollectionNamespace), nameof(BulkInsertOperation.MessageEncoderSettings), nameof(BulkInsertOperation.OperationName), nameof(BulkInsertOperation.Requests), nameof(BulkInsertOperation.WriteConcern) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, $"BulkUnmixedWriteOperationBase.{name}");
            }

            foreach (var requestsType in new[] { typeof(IEnumerable<InsertRequest>), typeof(List<InsertRequest>) })
            {
                var ctor = Constructor(type, typeof(CollectionNamespace), requestsType, typeof(MessageEncoderSettings));
                for (var i = 0; i < 3; i++)
                {
                    Param(ctor, i).WriteState.Should().Be(NullabilityState.NotNull, $"constructor({requestsType.Name}) parameter {i}");
                }
            }

            var createBatchOperation = type.GetMethod("CreateBatchOperation", BindingFlags.NonPublic | BindingFlags.Instance);
            Return(createBatchOperation).ReadState.Should().Be(NullabilityState.NotNull);
            Param(createBatchOperation, 0).WriteState.Should().Be(NullabilityState.NotNull);

            var batchType = typeof(BulkUnmixedWriteOperationBase<>).GetNestedType("Batch", BindingFlags.NonPublic);
            __context.Create(batchType.GetField("Requests")).ReadState.Should().Be(NullabilityState.NotNull);
            __context.Create(batchType.GetField("Result")).ReadState.Should().Be(NullabilityState.Nullable, "the result is set after the batch has been yielded");
        }

        [Fact]
        public void BulkUnmixedWriteOperationBase_should_guard_its_arguments_and_default_its_options()
        {
            var collectionNamespace = new CollectionNamespace("db", "coll");
            var requests = new[] { new InsertRequest(new BsonDocument("x", 1)) };
            var messageEncoderSettings = new MessageEncoderSettings();

            Record.Exception(() => new BulkInsertOperation(null, requests, messageEncoderSettings)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("collectionNamespace");
            Record.Exception(() => new BulkInsertOperation(collectionNamespace, null, messageEncoderSettings)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("requests");

            var subject = new BulkInsertOperation(collectionNamespace, requests, messageEncoderSettings);
            subject.CollectionNamespace.Should().BeSameAs(collectionNamespace);
            subject.Requests.Should().Equal(requests);
            subject.MessageEncoderSettings.Should().BeSameAs(messageEncoderSettings);
            subject.Comment.Should().BeNull();
            subject.WriteConcern.Should().BeSameAs(WriteConcern.Acknowledged);
            subject.OperationName.Should().Be("bulkWrite");
            Record.Exception(() => subject.WriteConcern = null).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("value");
            subject.Comment = "c";
            subject.Comment.Should().Be((BsonValue)"c");
            subject.Comment = null;
            subject.Comment.Should().BeNull();
        }

        [Fact]
        public void BulkWriteOperationResult_members_should_be_non_null()
        {
            foreach (var type in new[] { typeof(BulkWriteOperationResult), typeof(BulkWriteOperationResult.Acknowledged), typeof(BulkWriteOperationResult.Unacknowledged) })
            {
                Property(type, nameof(BulkWriteOperationResult.ProcessedRequests)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.ProcessedRequests");
                Property(type, nameof(BulkWriteOperationResult.Upserts)).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.Upserts");
            }

            Param(Constructor(typeof(BulkWriteOperationResult), typeof(int), typeof(IReadOnlyList<WriteRequest>)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(BulkWriteOperationResult.Unacknowledged), typeof(int), typeof(IReadOnlyList<WriteRequest>)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            var acknowledgedCtor = Constructor(typeof(BulkWriteOperationResult.Acknowledged), typeof(int), typeof(long), typeof(long), typeof(long), typeof(long?), typeof(IReadOnlyList<WriteRequest>), typeof(IReadOnlyList<BulkWriteOperationUpsert>));
            Param(acknowledgedCtor, 5).WriteState.Should().Be(NullabilityState.NotNull);
            Param(acknowledgedCtor, 6).WriteState.Should().Be(NullabilityState.NotNull);

#pragma warning disable SYSLIB0050 // Type.IsSerializable is obsolete
            typeof(BulkWriteOperationResult.Acknowledged).IsSerializable.Should().BeTrue();
            typeof(BulkWriteOperationResult.Unacknowledged).IsSerializable.Should().BeTrue();
#pragma warning restore SYSLIB0050
        }

        [Fact]
        public void BulkWriteOperationResult_Acknowledged_and_Unacknowledged_should_expose_their_values_or_throw()
        {
            var processedRequests = new WriteRequest[] { new InsertRequest(new BsonDocument("x", 1)) };
            var upserts = new BulkWriteOperationUpsert[0];

            var acknowledged = new BulkWriteOperationResult.Acknowledged(1, 2, 3, 4, 5, processedRequests, upserts);
            acknowledged.IsAcknowledged.Should().BeTrue();
            acknowledged.RequestCount.Should().Be(1);
            acknowledged.MatchedCount.Should().Be(2);
            acknowledged.DeletedCount.Should().Be(3);
            acknowledged.InsertedCount.Should().Be(4);
            acknowledged.IsModifiedCountAvailable.Should().BeTrue();
            acknowledged.ModifiedCount.Should().Be(5);
            acknowledged.ProcessedRequests.Should().BeSameAs(processedRequests);
            acknowledged.Upserts.Should().BeSameAs(upserts);

            var withoutModifiedCount = new BulkWriteOperationResult.Acknowledged(1, 0, 0, 0, null, processedRequests, upserts);
            withoutModifiedCount.IsModifiedCountAvailable.Should().BeFalse();
            Record.Exception(() => withoutModifiedCount.ModifiedCount).Should().BeOfType<NotSupportedException>();

            var unacknowledged = new BulkWriteOperationResult.Unacknowledged(1, processedRequests);
            unacknowledged.IsAcknowledged.Should().BeFalse();
            unacknowledged.ProcessedRequests.Should().BeSameAs(processedRequests);
            Record.Exception(() => unacknowledged.Upserts).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => unacknowledged.DeletedCount).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => unacknowledged.ModifiedCount).Should().BeOfType<NotSupportedException>();
        }

        [Theory]
        [InlineData(typeof(ReplacementElementNameValidator))]
        [InlineData(typeof(UpdateElementNameValidator))]
        [InlineData(typeof(UpdateOrReplacementElementNameValidator))]
        public void Element_name_validators_should_match_the_non_null_IElementNameValidator_contract(Type type)
        {
            var getValidator = Method(type, nameof(IElementNameValidator.GetValidatorForChildContent), typeof(string));
            Return(getValidator).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getValidator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(IElementNameValidator.IsValidElementName), typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            if (type != typeof(UpdateOrReplacementElementNameValidator))
            {
                Property(type, "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            }
            else
            {
                __context.Create(type.GetField("_chosenValidator", BindingFlags.NonPublic | BindingFlags.Instance)).ReadState.Should().Be(NullabilityState.Nullable, "chosen by the first element name");
            }

            var subject = (IElementNameValidator)Activator.CreateInstance(type);
            Record.Exception(() => subject.IsValidElementName(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("elementName");
        }

        [Fact]
        public void Element_name_validators_should_validate_documents()
        {
            ReplacementElementNameValidator.Instance.IsValidElementName("x").Should().BeTrue();
            ReplacementElementNameValidator.Instance.IsValidElementName("$set").Should().BeFalse();
            ReplacementElementNameValidator.Instance.IsValidElementName("").Should().BeFalse();
            ReplacementElementNameValidator.Instance.GetValidatorForChildContent("x").Should().BeSameAs(NoOpElementNameValidator.Instance);
            UpdateElementNameValidator.Instance.IsValidElementName("$set").Should().BeTrue();
            UpdateElementNameValidator.Instance.IsValidElementName("x").Should().BeFalse();
            UpdateElementNameValidator.Instance.GetValidatorForChildContent("$set").Should().BeSameAs(NoOpElementNameValidator.Instance);

            // unchanged: asking for a child validator before any element name was validated throws NullReferenceException
            Record.Exception(() => new UpdateOrReplacementElementNameValidator().GetValidatorForChildContent("x")).Should().BeOfType<NullReferenceException>();

            static void Write(BsonDocument document, IElementNameValidator validator)
            {
                using var writer = new BsonDocumentWriter(new BsonDocument());
                writer.PushElementNameValidator(validator);
                BsonDocumentSerializer.Instance.Serialize(BsonSerializationContext.CreateRoot(writer), document);
            }

            var update = new BsonDocument("$set", new BsonDocument("$x", 1));
            var replacement = new BsonDocument { { "x", 1 }, { "y", new BsonDocument("$z", 1) } };
            Write(update, new UpdateOrReplacementElementNameValidator());
            Write(replacement, new UpdateOrReplacementElementNameValidator());
            Write(update, UpdateElementNameValidator.Instance);
            Write(replacement, ReplacementElementNameValidator.Instance);
            Record.Exception(() => Write(new BsonDocument { { "$set", 1 }, { "x", 1 } }, new UpdateOrReplacementElementNameValidator())).Should().BeOfType<BsonSerializationException>();
            Record.Exception(() => Write(new BsonDocument { { "x", 1 }, { "$set", 1 } }, new UpdateOrReplacementElementNameValidator())).Should().BeOfType<BsonSerializationException>();
            Record.Exception(() => Write(replacement, UpdateElementNameValidator.Instance)).Should().BeOfType<BsonSerializationException>();
        }

        private sealed class ReversingFieldCryptor : IBinaryCommandFieldEncryptor, IBinaryDocumentFieldDecryptor
        {
            public byte[] DecryptFields(byte[] encryptedDocumentBytes, CancellationToken cancellationToken) => Enumerable.Reverse(encryptedDocumentBytes).ToArray();
            public Task<byte[]> DecryptFieldsAsync(byte[] encryptedDocumentBytes, CancellationToken cancellationToken) => Task.FromResult(DecryptFields(encryptedDocumentBytes, cancellationToken));
            public byte[] EncryptFields(string databaseName, byte[] unencryptedCommandBytes, CancellationToken cancellationToken) => Enumerable.Reverse(unencryptedCommandBytes).ToArray();
            public Task<byte[]> EncryptFieldsAsync(string databaseName, byte[] unencryptedCommandBytes, CancellationToken cancellationToken) => Task.FromResult(EncryptFields(databaseName, unencryptedCommandBytes, cancellationToken));
        }

        [Fact]
        public async Task Binary_field_encryptor_and_decryptor_should_be_non_null_in_and_out()
        {
            var encrypt = Method(typeof(IBinaryCommandFieldEncryptor), nameof(IBinaryCommandFieldEncryptor.EncryptFields), typeof(string), typeof(byte[]), typeof(CancellationToken));
            var encryptAsync = Method(typeof(IBinaryCommandFieldEncryptor), nameof(IBinaryCommandFieldEncryptor.EncryptFieldsAsync), typeof(string), typeof(byte[]), typeof(CancellationToken));
            var decrypt = Method(typeof(IBinaryDocumentFieldDecryptor), nameof(IBinaryDocumentFieldDecryptor.DecryptFields), typeof(byte[]), typeof(CancellationToken));
            var decryptAsync = Method(typeof(IBinaryDocumentFieldDecryptor), nameof(IBinaryDocumentFieldDecryptor.DecryptFieldsAsync), typeof(byte[]), typeof(CancellationToken));
            foreach (var method in new[] { encrypt, encryptAsync })
            {
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name} databaseName");
                Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name} bytes");
            }
            foreach (var method in new[] { decrypt, decryptAsync })
            {
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name} bytes");
            }
            Return(encrypt).ReadState.Should().Be(NullabilityState.NotNull);
            Return(decrypt).ReadState.Should().Be(NullabilityState.NotNull);
            Return(encryptAsync).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Return(decryptAsync).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            IBinaryCommandFieldEncryptor encryptor = new ReversingFieldCryptor();
            IBinaryDocumentFieldDecryptor decryptor = new ReversingFieldCryptor();
            var bytes = new byte[] { 1, 2, 3 };
            decryptor.DecryptFields(encryptor.EncryptFields("db", bytes, CancellationToken.None), CancellationToken.None).Should().Equal(bytes);
            (await decryptor.DecryptFieldsAsync(await encryptor.EncryptFieldsAsync("db", bytes, CancellationToken.None), CancellationToken.None)).Should().Equal(bytes);
            var noop = new MongoDB.Driver.Encryption.NoopBinaryDocumentFieldCryptor();
            noop.EncryptFields("db", bytes, CancellationToken.None).Should().BeSameAs(bytes);
            noop.DecryptFields(bytes, CancellationToken.None).Should().BeSameAs(bytes);
        }

        [Fact]
        public void Gssapi_exceptions_should_accept_a_null_message()
        {
            Param(Constructor(typeof(GssapiException), typeof(string)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Constructor(typeof(LibgssapiException), typeof(string)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Constructor(typeof(MongoDB.Driver.Authentication.Gssapi.Sspi.Win32Exception), typeof(long), typeof(string)), 1).WriteState.Should().Be(NullabilityState.Nullable);

            var libgssapiException = new LibgssapiException(null);
            libgssapiException.Message.Should().NotBeNull();
            libgssapiException.Should().BeAssignableTo<GssapiException>();
            new LibgssapiException("m").Message.Should().Be("m");

            var win32Exception = new MongoDB.Driver.Authentication.Gssapi.Sspi.Win32Exception(0x80090308L);
            win32Exception.HResult.Should().Be(unchecked((int)0x80090308L));
            win32Exception.Should().BeAssignableTo<GssapiException>();
            typeof(System.ComponentModel.Win32Exception).IsAssignableFrom(win32Exception.GetType()).Should().BeFalse(); // a custom type, not the BCL one
            var win32WithMessage = new MongoDB.Driver.Authentication.Gssapi.Sspi.Win32Exception(5, null);
            win32WithMessage.HResult.Should().Be(5);
            win32WithMessage.Message.Should().NotBeNull();
        }

        [Fact]
        public void ISaslMechanism_members_should_have_the_expected_nullability()
        {
            var type = typeof(ISaslMechanism);
            Property(type, nameof(ISaslMechanism.Name)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ISaslMechanism.DatabaseName)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(ISaslMechanism.CreateSpeculativeAuthenticationStep), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.Nullable, "null when speculative authentication is not supported");
            var customize = Method(type, nameof(ISaslMechanism.CustomizeSaslStartCommand), typeof(BsonDocument));
            Param(customize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(customize).ReadState.Should().Be(NullabilityState.NotNull);
            var initialize = Method(type, nameof(ISaslMechanism.Initialize), typeof(SaslConversation), typeof(ConnectionDescription));
            Param(initialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(initialize, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(initialize).ReadState.Should().Be(NullabilityState.NotNull);

            var tryHandle = Method(type, nameof(ISaslMechanism.TryHandleAuthenticationException), typeof(MongoException), typeof(ISaslStep), typeof(SaslConversation), typeof(ConnectionDescription), typeof(ISaslStep).MakeByRefType());
            for (var i = 0; i < 4; i++)
            {
                Param(tryHandle, i).WriteState.Should().Be(NullabilityState.NotNull, $"TryHandleAuthenticationException parameter {i}");
            }
            Param(tryHandle, 4).ReadState.Should().Be(NullabilityState.Nullable);
            tryHandle.GetParameters()[4].GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();
        }

        [Fact]
        public void ISaslMechanismRegistry_members_should_have_the_expected_nullability()
        {
            var type = typeof(ISaslMechanismRegistry);
            var register = Method(type, nameof(ISaslMechanismRegistry.Register), typeof(string), typeof(Func<SaslContext, ISaslMechanism>));
            Param(register, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var factory = Param(register, 1);
            factory.WriteState.Should().Be(NullabilityState.NotNull);
            factory.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, "the factory receives the (guarded) context");
            factory.GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.NotNull, "the factory returns a mechanism");

            var tryCreate = Method(type, nameof(ISaslMechanismRegistry.TryCreate), typeof(SaslContext), typeof(ISaslMechanism).MakeByRefType());
            Param(tryCreate, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(tryCreate, 1).ReadState.Should().Be(NullabilityState.Nullable);
            tryCreate.GetParameters()[1].GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();
        }

        [Fact]
        public void SaslMechanismRegistry_should_guard_its_arguments_and_create_registered_mechanisms()
        {
            var registry = new SaslMechanismRegistry(); // a private registry: the global MongoClientSettings.Extensions is not touched
            Record.Exception(() => registry.Register(null, _ => new FakeSaslMechanism(null))).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("mechanismName");
            Record.Exception(() => registry.Register("FAKE", null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("factory");
            registry.Register("FAKE", _ => new FakeSaslMechanism(null));

            registry.TryCreate(new SaslContext { Mechanism = "FAKE" }, out var mechanism).Should().BeTrue();
            mechanism.Should().BeOfType<FakeSaslMechanism>();
            registry.TryCreate(new SaslContext { Mechanism = "OTHER" }, out var missing).Should().BeFalse();
            missing.Should().BeNull();
            Record.Exception(() => registry.TryCreate(null, out _)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("context");
            // unchanged: a context without a mechanism name throws from the dictionary lookup
            Record.Exception(() => registry.TryCreate(new SaslContext(), out _)).Should().BeOfType<ArgumentNullException>();
        }

        [Fact]
        public void ISaslStep_should_accept_a_null_conversation_and_null_server_bytes_and_may_return_nulls()
        {
            var type = typeof(ISaslStep);
            var execute = Method(type, nameof(ISaslStep.Execute), typeof(SaslConversation), typeof(byte[]), typeof(CancellationToken));
            var executeAsync = Method(type, nameof(ISaslStep.ExecuteAsync), typeof(SaslConversation), typeof(byte[]), typeof(CancellationToken));
            foreach (var method in new[] { execute, executeAsync })
            {
                Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable, $"{method.Name}: a speculative step gets no conversation");
                Param(method, 1).WriteState.Should().Be(NullabilityState.Nullable, $"{method.Name}: the first step gets no server bytes");
            }

            var result = Return(execute);
            result.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.Nullable, "null bytes: no round trip");
            result.GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable, "null next step: the conversation is complete");
            var asyncResult = Return(executeAsync).GenericTypeArguments[0];
            asyncResult.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.Nullable);
            asyncResult.GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable);
        }

        private sealed class RecordingSaslStep : ISaslStep
        {
            public int Calls { get; private set; }
            public SaslConversation LastConversation { get; private set; } = new SaslConversation(null, null);
            public byte[] LastBytes { get; private set; } = new byte[0];

            public (byte[] BytesToSendToServer, ISaslStep NextStep) Execute(SaslConversation conversation, byte[] bytesReceivedFromServer, CancellationToken cancellationToken)
            {
                Calls++;
                LastConversation = conversation;
                LastBytes = bytesReceivedFromServer;
                return (new byte[] { 1 }, null);
            }

            public Task<(byte[] BytesToSendToServer, ISaslStep NextStep)> ExecuteAsync(SaslConversation conversation, byte[] bytesReceivedFromServer, CancellationToken cancellationToken) =>
                Task.FromResult(Execute(conversation, bytesReceivedFromServer, cancellationToken));
        }

        private sealed class FakeSaslMechanism : ISaslMechanism
        {
            private readonly ISaslStep _speculativeStep;

            public FakeSaslMechanism(ISaslStep speculativeStep) => _speculativeStep = speculativeStep;

            public string Name => "FAKE";
            public string DatabaseName => "admin";
            public ISaslStep CreateSpeculativeAuthenticationStep() => _speculativeStep;
            public BsonDocument CustomizeSaslStartCommand(BsonDocument startCommand) => startCommand;
            public void OnReAuthenticationRequired() { }
            public ISaslStep Initialize(SaslConversation conversation, ConnectionDescription description) => new RecordingSaslStep();

            public bool TryHandleAuthenticationException(MongoException exception, ISaslStep step, SaslConversation conversation, ConnectionDescription description, out ISaslStep nextStep)
            {
                nextStep = null;
                return false;
            }
        }

        [Fact]
        public void SaslAuthenticator_should_execute_a_speculative_step_with_a_null_conversation_and_null_server_bytes()
        {
            using var operationContext = new OperationContext(NoCoreSession.NewHandle());
            var step = new RecordingSaslStep();
            var hello = new SaslAuthenticator(new FakeSaslMechanism(step), serverApi: null).CustomizeInitialHelloCommand(operationContext, new BsonDocument("hello", 1));

            step.Calls.Should().Be(1);
            step.LastConversation.Should().BeNull();
            step.LastBytes.Should().BeNull();
            var speculative = hello["speculativeAuthenticate"].AsBsonDocument;
            speculative["mechanism"].Should().Be((BsonValue)"FAKE");
            speculative["db"].Should().Be((BsonValue)"admin");

            // no speculative step (null): the hello command is returned unchanged
            var plainHello = new SaslAuthenticator(new FakeSaslMechanism(null), serverApi: null).CustomizeInitialHelloCommand(operationContext, new BsonDocument("hello", 1));
            plainHello.Should().Be(new BsonDocument("hello", 1));
        }

        [Fact]
        public void IOidcCallback_and_its_parameter_and_result_types_should_have_the_expected_nullability()
        {
            var type = typeof(IOidcCallback);
            var get = Method(type, nameof(IOidcCallback.GetOidcAccessToken), typeof(OidcCallbackParameters), typeof(CancellationToken));
            var getAsync = Method(type, nameof(IOidcCallback.GetOidcAccessTokenAsync), typeof(OidcCallbackParameters), typeof(CancellationToken));
            Param(get, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getAsync, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(get).ReadState.Should().Be(NullabilityState.NotNull, "a null response is rejected");
            Return(getAsync).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            Param(Constructor(typeof(OidcCallbackParameters), typeof(int), typeof(string)), 1).WriteState.Should().Be(NullabilityState.Nullable, "no principal name configured");
            Property(typeof(OidcCallbackParameters), nameof(OidcCallbackParameters.UserName)).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Constructor(typeof(OidcAccessToken), typeof(string), typeof(TimeSpan?)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(OidcAccessToken), nameof(OidcAccessToken.AccessToken)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(OidcAccessToken), nameof(OidcAccessToken.AccessToken)).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void OidcCallbackAdapter_should_reject_a_null_response_and_a_null_access_token()
        {
            var parameters = new OidcCallbackParameters(1, null);
            parameters.Version.Should().Be(1);
            parameters.UserName.Should().BeNull();

            var callback = new Mock<IOidcCallback>();
            callback.Setup(c => c.GetOidcAccessToken(It.IsAny<OidcCallbackParameters>(), It.IsAny<CancellationToken>())).Returns((OidcAccessToken)null);
            using (var adapter = new OidcCallbackAdapter(callback.Object, SystemClock.Instance))
            {
                Record.Exception(() => adapter.GetCredentials(parameters, CancellationToken.None)).Should().BeOfType<InvalidOperationException>();
            }

            callback.Setup(c => c.GetOidcAccessToken(It.IsAny<OidcCallbackParameters>(), It.IsAny<CancellationToken>())).Returns(new OidcAccessToken(null, null));
            using (var adapter = new OidcCallbackAdapter(callback.Object, SystemClock.Instance))
            {
                Record.Exception(() => adapter.GetCredentials(parameters, CancellationToken.None)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("accessToken");
            }

            var token = new OidcAccessToken("abc", TimeSpan.FromMinutes(1));
            callback.Setup(c => c.GetOidcAccessToken(It.IsAny<OidcCallbackParameters>(), It.IsAny<CancellationToken>())).Returns(token);
            using (var adapter = new OidcCallbackAdapter(callback.Object, SystemClock.Instance))
            {
                adapter.GetCredentials(parameters, CancellationToken.None).AccessToken.Should().Be("abc");
            }
            token.ExpiresIn.Should().Be(TimeSpan.FromMinutes(1));
        }

        [Fact]
        public void SaslContext_properties_should_be_nullable()
        {
            foreach (var name in new[] { nameof(SaslContext.EndPoint), nameof(SaslContext.ClusterEndPoints), nameof(SaslContext.Identity), nameof(SaslContext.IdentityEvidence), nameof(SaslContext.Mechanism), nameof(SaslContext.MechanismProperties) })
            {
                Property(typeof(SaslContext), name).ReadState.Should().Be(NullabilityState.Nullable, $"SaslContext.{name}: init-only, no constructor or guard");
            }

            var empty = new SaslContext();
            empty.EndPoint.Should().BeNull();
            empty.ClusterEndPoints.Should().BeNull();
            empty.Identity.Should().BeNull();
            empty.IdentityEvidence.Should().BeNull();
            empty.Mechanism.Should().BeNull();
            empty.MechanismProperties.Should().BeNull();

            var identity = new MongoExternalIdentity("user");
            var context = new SaslContext { Mechanism = "FAKE", Identity = identity, ClusterEndPoints = new[] { __endPoint1 } };
            context.Mechanism.Should().Be("FAKE");
            context.Identity.Should().BeSameAs(identity);
            context.EndPoint.Should().BeNull();
        }

        private sealed class RecordingDisposable : IDisposable
        {
            private readonly List<string> _log;
            private readonly string _name;

            public RecordingDisposable(List<string> log, string name)
            {
                _log = log;
                _name = name;
            }

            public void Dispose() => _log.Add(_name);
        }

        [Fact]
        public void SaslConversation_members_should_be_non_null_and_dispose_registered_items_once_in_reverse_order()
        {
            var ctor = Constructor(typeof(SaslConversation), typeof(ConnectionId), typeof(EndPoint));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(SaslConversation), nameof(SaslConversation.ConnectionId)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(SaslConversation), nameof(SaslConversation.EndPoint)).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(SaslConversation), nameof(SaslConversation.RegisterItemForDisposal), typeof(IDisposable)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var connectionId = new ConnectionId(new ServerId(__clusterId, __endPoint1));
            var log = new List<string>();
            var subject = new SaslConversation(connectionId, __endPoint1);
            subject.ConnectionId.Should().BeSameAs(connectionId);
            subject.EndPoint.Should().BeSameAs(__endPoint1);
            Record.Exception(() => subject.RegisterItemForDisposal(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("item");
            subject.RegisterItemForDisposal(new RecordingDisposable(log, "a"));
            subject.RegisterItemForDisposal(new RecordingDisposable(log, "b"));
            subject.Dispose();
            subject.Dispose();
            log.Should().Equal("b", "a");

            // unguarded, unchanged: SaslAuthenticator always passes the connection's id and end point
            new SaslConversation(null, null).ConnectionId.Should().BeNull();
        }
    }
}
#endif
