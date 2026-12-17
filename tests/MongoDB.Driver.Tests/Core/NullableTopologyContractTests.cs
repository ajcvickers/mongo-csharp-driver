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
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Clusters.ServerSelectors;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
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
    }
}
#endif
