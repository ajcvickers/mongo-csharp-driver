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
using System.Net;
using System.Reflection;
using System.Threading;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Clusters.ServerSelectors;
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
    }
}
#endif
