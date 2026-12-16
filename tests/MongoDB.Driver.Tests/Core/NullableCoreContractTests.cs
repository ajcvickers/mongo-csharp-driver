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
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
using Moq;
using Xunit;

namespace MongoDB.Driver.Core.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver Core/ public value types: annotations that
    // encode a deliberate decision must be visible to consumers through reflection. These tests never connect
    // to a server.
    public class NullableCoreContractTests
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

        private static void AssertEqualsAcceptsNull(Type type)
        {
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable, type.Name);
            Param(Method(type, "Equals", type), 0).WriteState.Should().Be(NullabilityState.Nullable, type.Name);
            Return(Method(type, "ToString")).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
        }

        private static void AssertEqualityOperatorsAcceptNull(Type type)
        {
            foreach (var name in new[] { "op_Equality", "op_Inequality" })
            {
                var op = Method(type, name, type, type);
                Param(op, 0).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.{name}");
                Param(op, 1).WriteState.Should().Be(NullabilityState.Nullable, $"{type.Name}.{name}");
            }
        }

        // ---- DatabaseNamespace ----

        [Fact]
        public void DatabaseNamespace_constructor_and_members_should_be_non_null()
        {
            var type = typeof(DatabaseNamespace);
            Param(Constructor(type, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(DatabaseNamespace.Admin)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(DatabaseNamespace.DatabaseName)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);

            // behavior: the guard rejects null; Equals tolerates null
            Assert.Throws<ArgumentNullException>(() => new DatabaseNamespace(null)).ParamName.Should().Be("databaseName");
            var subject = new DatabaseNamespace("db");
            subject.DatabaseName.Should().Be("db");
            subject.ToString().Should().Be("db");
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals((DatabaseNamespace)null).Should().BeFalse();
            DatabaseNamespace.Admin.DatabaseName.Should().Be("admin");
        }

        [Fact]
        public void DatabaseNamespace_IsValid_should_accept_null_and_return_false()
        {
            var isValid = Method(typeof(DatabaseNamespace), nameof(DatabaseNamespace.IsValid), typeof(string));
            Param(isValid, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(isValid.GetParameters()[0]).ReturnValue.Should().BeTrue();

            // behavior
            DatabaseNamespace.IsValid(null).Should().BeFalse();
            DatabaseNamespace.IsValid("").Should().BeFalse();
            DatabaseNamespace.IsValid("db").Should().BeTrue();
        }

        // ---- CollectionNamespace ----

        [Fact]
        public void CollectionNamespace_constructors_should_take_non_null_arguments()
        {
            var type = typeof(CollectionNamespace);
            var byName = Constructor(type, typeof(string), typeof(string));
            Param(byName, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(byName, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var byNamespace = Constructor(type, typeof(DatabaseNamespace), typeof(string));
            Param(byNamespace, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(byNamespace, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: the database guard throws ArgumentNullException; the collection-name guard (IsValid) throws ArgumentException
            Assert.Throws<ArgumentNullException>(() => new CollectionNamespace((string)null, "c")).ParamName.Should().Be("databaseName");
            Assert.Throws<ArgumentNullException>(() => new CollectionNamespace((DatabaseNamespace)null, "c")).ParamName.Should().Be("databaseNamespace");
            var exception = Assert.Throws<ArgumentException>(() => new CollectionNamespace("db", null));
            exception.GetType().Should().Be(typeof(ArgumentException));
            exception.ParamName.Should().Be("collectionName");
        }

        [Fact]
        public void CollectionNamespace_members_should_be_non_null_and_Equals_should_accept_null()
        {
            var type = typeof(CollectionNamespace);
            Property(type, nameof(CollectionNamespace.CollectionName)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(CollectionNamespace.DatabaseNamespace)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(CollectionNamespace.FullName)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);

            // behavior
            var subject = new CollectionNamespace("db", "c");
            subject.CollectionName.Should().Be("c");
            subject.DatabaseNamespace.Should().Be(new DatabaseNamespace("db"));
            subject.FullName.Should().Be("db.c");
            subject.ToString().Should().Be("db.c");
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals((CollectionNamespace)null).Should().BeFalse();
        }

        [Fact]
        public void CollectionNamespace_FromFullName_should_take_and_return_non_null()
        {
            var fromFullName = Method(typeof(CollectionNamespace), nameof(CollectionNamespace.FromFullName), typeof(string));
            Param(fromFullName, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(fromFullName).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => CollectionNamespace.FromFullName(null)).ParamName.Should().Be("fullName");
            CollectionNamespace.FromFullName("db.c.d").CollectionName.Should().Be("c.d");
        }

        [Fact]
        public void CollectionNamespace_IsValid_should_accept_null_and_return_false()
        {
            var isValid = Method(typeof(CollectionNamespace), nameof(CollectionNamespace.IsValid), typeof(string));
            Param(isValid, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Attribute<NotNullWhenAttribute>(isValid.GetParameters()[0]).ReturnValue.Should().BeTrue();

            // behavior
            CollectionNamespace.IsValid(null).Should().BeFalse();
            CollectionNamespace.IsValid(" ").Should().BeFalse();
            CollectionNamespace.IsValid("c").Should().BeTrue();
        }

        // ---- Tag / TagSet ----

        [Fact]
        public void Tag_should_take_and_expose_non_null_name_and_value()
        {
            var type = typeof(Tag);
            var ctor = Constructor(type, typeof(string), typeof(string));
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(Tag.Name)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(Tag.Value)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);

            // behavior
            Assert.Throws<ArgumentNullException>(() => new Tag(null, "v")).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => new Tag("n", null)).ParamName.Should().Be("value");
            var subject = new Tag("n", "v");
            subject.ToString().Should().Be("n : v");
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals((Tag)null).Should().BeFalse();
        }

        [Fact]
        public void TagSet_should_take_and_expose_non_null_tags()
        {
            var type = typeof(TagSet);
            var ctor = Constructor(type, typeof(IEnumerable<Tag>));
            var tagsParameter = Param(ctor, 0);
            tagsParameter.WriteState.Should().Be(NullabilityState.NotNull);
            tagsParameter.GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            var tags = Property(type, nameof(TagSet.Tags));
            tags.ReadState.Should().Be(NullabilityState.NotNull);
            tags.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, nameof(TagSet.ContainsAll), type), 0).WriteState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);

            // behavior: the constructor guards; ContainsAll(null) throws NullReferenceException (unguarded, unchanged)
            Assert.Throws<ArgumentNullException>(() => new TagSet(null)).ParamName.Should().Be("tags");
            var subject = new TagSet(new[] { new Tag("b", "2"), new Tag("a", "1") });
            subject.Tags.Select(t => t.Name).Should().Equal("a", "b");
            subject.ContainsAll(new TagSet(new[] { new Tag("a", "1") })).Should().BeTrue();
            Assert.Throws<NullReferenceException>(() => subject.ContainsAll(null));
            new TagSet().ToString().Should().Be("{ }");
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals((TagSet)null).Should().BeFalse();
        }

        // ---- Optional ----

        [Fact]
        public void Optional_T_should_carry_its_own_nullability()
        {
            // T is not annotated with '?': the type argument decides (Optional<string?> vs Optional<string>).
            // NullabilityInfoContext reports an unconstrained T as Nullable whether or not it carries '?', so check
            // that the members are annotated (not Unknown) and that no NullableAttribute(2) ('T?') was emitted.
            var openType = typeof(Optional<>);
            var value = openType.GetProperty("Value").GetMethod;
            var withDefault = openType.GetMethods().Single(m => m.Name == "WithDefault");
            var replaces = openType.GetMethods().Single(m => m.Name == "Replaces");
            var ctor = openType.GetConstructors().Single();
            var implicitOperator = openType.GetMethods().Single(m => m.Name == "op_Implicit");
            foreach (var parameter in new[] { value.ReturnParameter, withDefault.ReturnParameter, withDefault.GetParameters()[0], replaces.GetParameters()[0], ctor.GetParameters()[0], implicitOperator.GetParameters()[0] })
            {
                __context.Create(parameter).ReadState.Should().NotBe(NullabilityState.Unknown, $"{parameter.Member.Name}.{parameter.Name}");
                IsAnnotatedNullable(parameter).Should().BeFalse($"{parameter.Member.Name}.{parameter.Name}");
            }

            // behavior: null is an ordinary value for a reference-type T
            var withNull = new Optional<string>(null);
            withNull.HasValue.Should().BeTrue();
            withNull.Value.Should().BeNull();
            withNull.WithDefault("x").Should().BeNull();
            withNull.Replaces("x").Should().BeTrue();
            default(Optional<string>).WithDefault(null).Should().BeNull();
            default(Optional<string>).Replaces(null).Should().BeFalse();
            Assert.Throws<InvalidOperationException>(() => default(Optional<string>).Value);
        }

        [Fact]
        public void Optional_factory_methods_should_carry_type_argument_nullability()
        {
            var type = typeof(Optional);
            var create = type.GetMethods().Single(m => m.Name == nameof(Optional.Create));
            Param(create, 0).ReadState.Should().NotBe(NullabilityState.Unknown);
            IsAnnotatedNullable(create.GetParameters()[0]).Should().BeFalse();

            var enumerable = type.GetMethods().Single(m => m.Name == nameof(Optional.Enumerable));
            var enumerableParameter = Param(enumerable, 0);
            enumerableParameter.WriteState.Should().Be(NullabilityState.NotNull);
            Return(enumerable).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Optional.Create<string>(null).Value.Should().BeNull();
            var items = new[] { 1, 2 };
            Optional.Enumerable(items).Value.Should().BeSameAs(items);
        }

        // ---- ServerApiVersion / ServerApi ----

        [Fact]
        public void ServerApiVersion_should_be_non_null_and_equality_should_accept_null()
        {
            var type = typeof(ServerApiVersion);
            Property(type, nameof(ServerApiVersion.V1)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);
            AssertEqualityOperatorsAcceptNull(type);

            // behavior
            ServerApiVersion.V1.ToString().Should().Be("1");
            (ServerApiVersion.V1 == null).Should().BeFalse();
            (ServerApiVersion.V1 != null).Should().BeTrue();
            ((ServerApiVersion)null == null).Should().BeTrue();
            ServerApiVersion.V1.Equals((object)null).Should().BeFalse();
            ServerApiVersion.V1.Equals((ServerApiVersion)null).Should().BeFalse();
        }

        [Fact]
        public void ServerApi_should_take_non_null_version_and_equality_should_accept_null()
        {
            var type = typeof(ServerApi);
            var ctor = type.GetConstructors().Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ServerApi.Version)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ServerApi.Strict)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(ServerApi.DeprecationErrors)).ReadState.Should().Be(NullabilityState.Nullable);
            AssertEqualsAcceptsNull(type);
            AssertEqualityOperatorsAcceptNull(type);

            // behavior
            Assert.Throws<ArgumentNullException>(() => new ServerApi(null)).ParamName.Should().Be("version");
            var subject = new ServerApi(ServerApiVersion.V1);
            subject.Strict.Should().NotHaveValue();
            subject.DeprecationErrors.Should().NotHaveValue();
            (subject == null).Should().BeFalse();
            ((ServerApi)null == null).Should().BeTrue();
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals((ServerApi)null).Should().BeFalse();
            subject.ToString().Should().Be("{ Version : 1 }");
        }

        // ---- CreateIndexCommitQuorum ----

        [Fact]
        public void CreateIndexCommitQuorum_static_instances_factories_and_ToBsonValue_should_be_non_null()
        {
            var type = typeof(CreateIndexCommitQuorum);
            Property(type, nameof(CreateIndexCommitQuorum.Majority)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(CreateIndexCommitQuorum.VotingMembers)).ReadState.Should().Be(NullabilityState.NotNull);
            var createWithMode = Method(type, nameof(CreateIndexCommitQuorum.Create), typeof(string));
            Param(createWithMode, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(createWithMode).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(CreateIndexCommitQuorum.Create), typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(CreateIndexCommitQuorum.ToBsonValue))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(CreateIndexCommitQuorumWithMode), typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(typeof(CreateIndexCommitQuorumWithMode), nameof(CreateIndexCommitQuorumWithMode.Mode)).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => CreateIndexCommitQuorum.Create(null)).ParamName.Should().Be("mode");
            CreateIndexCommitQuorum.Majority.ToBsonValue().Should().Be(new BsonString("majority"));
            CreateIndexCommitQuorum.Create(2).ToBsonValue().Should().Be(new BsonInt32(2));
        }

        // ---- ReadPreferenceHedge ----

#pragma warning disable CS0618 // Type or member is obsolete
        [Fact]
        public void ReadPreferenceHedge_should_be_non_null_and_Equals_should_accept_null()
        {
            var type = typeof(ReadPreferenceHedge);
            Property(type, nameof(ReadPreferenceHedge.Disabled)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ReadPreferenceHedge.Enabled)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(ReadPreferenceHedge.ToBsonDocument))).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);

            // behavior
            ReadPreferenceHedge.Enabled.ToBsonDocument().Should().Be(new BsonDocument("enabled", true));
            ReadPreferenceHedge.Enabled.Equals((object)null).Should().BeFalse();
            ReadPreferenceHedge.Enabled.Equals((ReadPreferenceHedge)null).Should().BeFalse();
        }
#pragma warning restore CS0618

        // ---- TimeSeriesOptions ----

        [Fact]
        public void TimeSeriesOptions_should_have_non_null_time_field_and_nullable_meta_field()
        {
            var type = typeof(TimeSeriesOptions);
            var ctor = type.GetConstructors().Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(TimeSeriesOptions.TimeField)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(TimeSeriesOptions.MetaField)).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(TimeSeriesOptions.ToBsonDocument))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: an unset (or null) meta field is null and omitted from the document
            Assert.Throws<ArgumentNullException>(() => new TimeSeriesOptions(null)).ParamName.Should().Be("timeField");
            var subject = new TimeSeriesOptions("t");
            subject.MetaField.Should().BeNull();
            subject.ToBsonDocument().Should().Be(new BsonDocument("timeField", "t"));
            new TimeSeriesOptions("t", metaField: new Optional<string>(null)).MetaField.Should().BeNull();
            new TimeSeriesOptions("t", metaField: "m", granularity: TimeSeriesGranularity.Hours).ToBsonDocument()
                .Should().Be(new BsonDocument { { "timeField", "t" }, { "metaField", "m" }, { "granularity", "hours" } });
        }

        // ---- TransactionOptions ----

        [Fact]
        public void TransactionOptions_concerns_and_preference_should_be_nullable()
        {
            var type = typeof(TransactionOptions);
            var ctor = type.GetConstructors().Single();
            var with = Method(type, nameof(TransactionOptions.With), ctor.GetParameters().Select(p => p.ParameterType).ToArray());
            foreach (var method in new MethodBase[] { ctor, with })
            {
                for (var i = 0; i < 3; i++)
                {
                    Param(method, i).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable, $"{method.Name} parameter {i}");
                }
            }
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(TransactionOptions.ReadConcern)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(TransactionOptions.ReadPreference)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(TransactionOptions.WriteConcern)).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior: unset values are null, and With can reset a value to null
            var unset = new TransactionOptions();
            unset.ReadConcern.Should().BeNull();
            unset.ReadPreference.Should().BeNull();
            unset.WriteConcern.Should().BeNull();
            unset.MaxCommitTime.Should().NotHaveValue();
            var subject = new TransactionOptions(readConcern: ReadConcern.Majority, writeConcern: WriteConcern.WMajority);
            subject.With(readPreference: ReadPreference.Secondary).ReadConcern.Should().BeSameAs(ReadConcern.Majority);
            subject.With(readConcern: new Optional<ReadConcern>(null)).ReadConcern.Should().BeNull();
            subject.With(readConcern: new Optional<ReadConcern>(null)).WriteConcern.Should().BeSameAs(WriteConcern.WMajority);
        }

        // ---- ReadConcern ----

        [Fact]
        public void ReadConcern_static_instances_and_members_should_be_non_null()
        {
            var type = typeof(ReadConcern);
            foreach (var name in new[] { nameof(ReadConcern.Available), nameof(ReadConcern.Default), nameof(ReadConcern.Linearizable), nameof(ReadConcern.Local), nameof(ReadConcern.Majority), nameof(ReadConcern.Snapshot) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            var fromBsonDocument = Method(type, nameof(ReadConcern.FromBsonDocument), typeof(BsonDocument));
            Param(fromBsonDocument, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(fromBsonDocument).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(ReadConcern.ToBsonDocument))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(ReadConcern.With), typeof(Optional<ReadConcernLevel?>))).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ReadConcern.Level)).ReadState.Should().Be(NullabilityState.Nullable);
            AssertEqualsAcceptsNull(type);

            // behavior: unset level is the server default (omitted from the document); With(level: null) resets it
            ReadConcern.Default.Level.HasValue.Should().BeFalse();
            ReadConcern.Default.IsServerDefault.Should().BeTrue();
            ReadConcern.Default.ToBsonDocument().Should().Be(new BsonDocument());
            ReadConcern.Default.ToString().Should().Be("{ }");
            ReadConcern.Majority.ToBsonDocument().Should().Be(new BsonDocument("level", "majority"));
            ReadConcern.Majority.With(level: null).Should().Be(ReadConcern.Default);
            ReadConcern.Majority.With().Should().BeSameAs(ReadConcern.Majority);
            ReadConcern.Majority.Equals((object)null).Should().BeFalse();
            ReadConcern.Majority.Equals((ReadConcern)null).Should().BeFalse();

            // behavior: FromBsonDocument is unguarded (null throws NullReferenceException, unchanged); an empty or
            // unrelated document gives the default read concern
            Assert.Throws<NullReferenceException>(() => ReadConcern.FromBsonDocument(null));
            ReadConcern.FromBsonDocument(new BsonDocument()).Should().BeSameAs(ReadConcern.Default);
            ReadConcern.FromBsonDocument(new BsonDocument("other", 1)).Should().BeSameAs(ReadConcern.Default);
            ReadConcern.FromBsonDocument(new BsonDocument("level", "snapshot")).Should().BeSameAs(ReadConcern.Snapshot);
        }

        // ---- WriteConcern ----

        [Fact]
        public void WriteConcern_static_instances_and_members_should_be_non_null()
        {
            var type = typeof(WriteConcern);
            foreach (var name in new[] { nameof(WriteConcern.Acknowledged), nameof(WriteConcern.Unacknowledged), nameof(WriteConcern.W1), nameof(WriteConcern.W2), nameof(WriteConcern.W3), nameof(WriteConcern.WMajority) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            var fromBsonDocument = Method(type, nameof(WriteConcern.FromBsonDocument), typeof(BsonDocument));
            Param(fromBsonDocument, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(fromBsonDocument).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(WriteConcern.ToBsonDocument))).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);

            // behavior
            WriteConcern.Acknowledged.IsServerDefault.Should().BeTrue();
            WriteConcern.Acknowledged.IsAcknowledged.Should().BeTrue();
            WriteConcern.Unacknowledged.IsAcknowledged.Should().BeFalse();
            WriteConcern.Acknowledged.ToBsonDocument().Should().Be(new BsonDocument());
            WriteConcern.Acknowledged.ToString().Should().Be("{ }");
            WriteConcern.WMajority.ToString().Should().Be("{ w : \"majority\" }");
            WriteConcern.W1.Equals((object)null).Should().BeFalse();
            WriteConcern.W1.Equals((WriteConcern)null).Should().BeFalse();

            // behavior: FromBsonDocument is unguarded (null throws NullReferenceException, unchanged); an empty or
            // unrelated document gives Acknowledged
            Assert.Throws<NullReferenceException>(() => WriteConcern.FromBsonDocument(null));
            WriteConcern.FromBsonDocument(new BsonDocument()).Should().BeSameAs(WriteConcern.Acknowledged);
            WriteConcern.FromBsonDocument(new BsonDocument("other", 1)).Should().BeSameAs(WriteConcern.Acknowledged);
            var document = new BsonDocument { { "w", "majority" }, { "wtimeout", 100.0 }, { "fsync", true }, { "j", true } };
            WriteConcern.FromBsonDocument(document).ToBsonDocument().Should().Be(document);
        }

        [Fact]
        public void WriteConcern_W_should_be_nullable_and_constructors_and_With_should_accept_a_null_w()
        {
            var type = typeof(WriteConcern);
            Property(type, nameof(WriteConcern.W)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(WriteConcern.WTimeout)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(WriteConcern.FSync)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(WriteConcern.Journal)).ReadState.Should().Be(NullabilityState.Nullable);
            var optionalTypes = new[] { typeof(Optional<WriteConcern.WValue>), typeof(Optional<TimeSpan?>), typeof(Optional<bool?>), typeof(Optional<bool?>) };
            var byWValue = Constructor(type, optionalTypes);
            Param(byWValue, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable);
            var withWValue = Method(type, nameof(WriteConcern.With), optionalTypes);
            Param(withWValue, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable);
            Return(withWValue).ReadState.Should().Be(NullabilityState.NotNull);
            var modeTypes = new[] { typeof(string), typeof(Optional<TimeSpan?>), typeof(Optional<bool?>), typeof(Optional<bool?>) };
            Param(Constructor(type, modeTypes), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var withMode = Method(type, nameof(WriteConcern.With), modeTypes);
            Param(withMode, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(withMode).ReadState.Should().Be(NullabilityState.NotNull);
            var countTypes = new[] { typeof(int), typeof(Optional<TimeSpan?>), typeof(Optional<bool?>), typeof(Optional<bool?>) };
            Return(Method(type, nameof(WriteConcern.With), countTypes)).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: an unset or null w is null; With(w: null) resets it; a null mode is rejected
            WriteConcern.Acknowledged.W.Should().BeNull();
            new WriteConcern(w: new Optional<WriteConcern.WValue>(null)).W.Should().BeNull();
            new WriteConcern(w: new Optional<WriteConcern.WValue>(null), journal: true).ToBsonDocument().Should().Be(new BsonDocument("j", true));
            var reset = WriteConcern.W2.With(w: null);
            reset.W.Should().BeNull();
            reset.Should().Be(WriteConcern.Acknowledged);
            WriteConcern.W2.With(wTimeout: TimeSpan.FromSeconds(1)).W.Should().Be((WriteConcern.WValue)2);
            Assert.Throws<ArgumentNullException>(() => new WriteConcern((string)null)).ParamName.Should().Be("mode");
            Assert.Throws<ArgumentNullException>(() => WriteConcern.W1.With((string)null)).ParamName.Should().Be("mode");
            Assert.Throws<MongoConfigurationException>(() => new WriteConcern(0, journal: true));
        }

        [Fact]
        public void WriteConcern_WValue_conversions_and_Parse_should_tell_the_truth_about_null()
        {
            var type = typeof(WriteConcern.WValue);
            var parse = Method(type, nameof(WriteConcern.WValue.Parse), typeof(string));
            Param(parse, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(parse).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "op_Implicit", typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);
            var fromNullableInt = Method(type, "op_Implicit", typeof(int?));
            Return(fromNullableInt).ReadState.Should().Be(NullabilityState.Nullable);
            fromNullableInt.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>().ParameterName.Should().Be("value");
            var fromString = Method(type, "op_Implicit", typeof(string));
            Param(fromString, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(fromString).ReadState.Should().Be(NullabilityState.Nullable);
            fromString.ReturnParameter.GetCustomAttribute<NotNullIfNotNullAttribute>().ParameterName.Should().Be("value");
            Param(Method(type, nameof(WriteConcern.WValue.Equals), type), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, nameof(WriteConcern.WValue.ToBsonValue))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: null converts to null, non-null to non-null; Parse rejects null (via the WMode guard)
            ((WriteConcern.WValue)(string)null).Should().BeNull();
            ((WriteConcern.WValue)(int?)null).Should().BeNull();
            ((WriteConcern.WValue)"majority").Should().Be(WriteConcern.WMode.Majority);
            ((WriteConcern.WValue)(int?)2).Should().Be(new WriteConcern.WCount(2));
            Assert.Throws<ArgumentNullException>(() => WriteConcern.WValue.Parse(null)).ParamName.Should().Be("mode");
            WriteConcern.WValue.Parse("2").Should().Be(new WriteConcern.WCount(2));
            WriteConcern.WValue.Parse("tag").Should().Be(new WriteConcern.WMode("tag"));
            ((WriteConcern.WValue)1).Equals((WriteConcern.WValue)null).Should().BeFalse();
            ((WriteConcern.WValue)1).ToBsonValue().Should().Be(new BsonInt32(1));
        }

        [Fact]
        public void WriteConcern_WCount_and_WMode_should_be_non_null_and_Equals_should_accept_null()
        {
            AssertEqualsAcceptsNull(typeof(WriteConcern.WCount));
            AssertEqualsAcceptsNull(typeof(WriteConcern.WMode));
            Return(Method(typeof(WriteConcern.WCount), nameof(WriteConcern.WCount.ToBsonValue))).ReadState.Should().Be(NullabilityState.NotNull);
            var modeType = typeof(WriteConcern.WMode);
            Param(Constructor(modeType, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(modeType, nameof(WriteConcern.WMode.Majority)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(modeType, nameof(WriteConcern.WMode.Value)).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(modeType, nameof(WriteConcern.WMode.ToBsonValue))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => new WriteConcern.WMode(null)).ParamName.Should().Be("mode");
            Assert.Throws<ArgumentException>(() => new WriteConcern.WMode(""));
            WriteConcern.WMode.Majority.Value.Should().Be("majority");
            WriteConcern.WMode.Majority.ToString().Should().Be("majority");
            new WriteConcern.WCount(3).ToString().Should().Be("3");
            WriteConcern.WMode.Majority.Equals((object)null).Should().BeFalse();
            WriteConcern.WMode.Majority.Equals((WriteConcern.WMode)null).Should().BeFalse();
            new WriteConcern.WCount(3).Equals((object)null).Should().BeFalse();
            new WriteConcern.WCount(3).Equals((WriteConcern.WCount)null).Should().BeFalse();
        }

        // ---- WriteConcernResult ----

        [Fact]
        public void WriteConcernResult_should_take_a_non_null_response_and_expose_nullable_optional_values()
        {
            var type = typeof(WriteConcernResult);
            Param(Constructor(type, typeof(BsonDocument)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(WriteConcernResult.Response)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(WriteConcernResult.LastErrorMessage)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(WriteConcernResult.Upserted)).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior
            Assert.Throws<ArgumentNullException>(() => new WriteConcernResult(null)).ParamName.Should().Be("response");
            var empty = new WriteConcernResult(new BsonDocument());
            empty.LastErrorMessage.Should().BeNull();
            empty.Upserted.Should().BeNull();
            empty.HasLastErrorMessage.Should().BeFalse();
            empty.DocumentsAffected.Should().Be(0);
            empty.UpdatedExisting.Should().BeFalse();
            var response = new BsonDocument { { "n", 1 }, { "err", "boom" }, { "upserted", 42 } };
            var subject = new WriteConcernResult(response);
            subject.Response.Should().BeSameAs(response);
            subject.LastErrorMessage.Should().Be("boom");
            subject.HasLastErrorMessage.Should().BeTrue();
            subject.Upserted.Should().Be(new BsonInt32(42));
            subject.DocumentsAffected.Should().Be(1);
        }

        // ---- ReadPreference ----

#pragma warning disable CS0618 // Type or member is obsolete
        [Fact]
        public void ReadPreference_should_accept_null_tag_sets_and_hedge_and_expose_non_null_tag_sets()
        {
            var type = typeof(ReadPreference);
            foreach (var name in new[] { nameof(ReadPreference.Nearest), nameof(ReadPreference.Primary), nameof(ReadPreference.PrimaryPreferred), nameof(ReadPreference.Secondary), nameof(ReadPreference.SecondaryPreferred) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            var ctor = Constructor(type, typeof(ReadPreferenceMode), typeof(IEnumerable<TagSet>), typeof(TimeSpan?), typeof(ReadPreferenceHedge));
            var tagSetsParameter = Param(ctor, 1);
            tagSetsParameter.WriteState.Should().Be(NullabilityState.Nullable);
            tagSetsParameter.GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 3).WriteState.Should().Be(NullabilityState.Nullable);
            var tagSets = Property(type, nameof(ReadPreference.TagSets));
            tagSets.ReadState.Should().Be(NullabilityState.NotNull);
            tagSets.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ReadPreference.Hedge)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(ReadPreference.MaxStaleness)).ReadState.Should().Be(NullabilityState.Nullable);
            var withTagSets = Method(type, nameof(ReadPreference.With), typeof(IEnumerable<TagSet>));
            Param(withTagSets, 0).WriteState.Should().Be(NullabilityState.Nullable);
            var withHedge = Method(type, nameof(ReadPreference.With), typeof(ReadPreferenceHedge));
            Param(withHedge, 0).WriteState.Should().Be(NullabilityState.Nullable);
            var withMode = Method(type, nameof(ReadPreference.With), typeof(ReadPreferenceMode));
            var withMaxStaleness = Method(type, nameof(ReadPreference.With), typeof(TimeSpan?));
            foreach (var with in new[] { withTagSets, withHedge, withMode, withMaxStaleness })
            {
                Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            }
            AssertEqualsAcceptsNull(type);

            // behavior: null tag sets become empty; a null hedge is "no hedge"
            new ReadPreference(ReadPreferenceMode.Secondary, tagSets: null).TagSets.Should().BeEmpty();
            var tagged = ReadPreference.Secondary.With(new[] { new TagSet(new[] { new Tag("dc", "ny") }) });
            tagged.TagSets.Should().HaveCount(1);
            tagged.With((IEnumerable<TagSet>)null).TagSets.Should().BeEmpty();
            var hedged = ReadPreference.Secondary.With(ReadPreferenceHedge.Enabled);
            hedged.Hedge.Should().BeSameAs(ReadPreferenceHedge.Enabled);
            hedged.With((ReadPreferenceHedge)null).Hedge.Should().BeNull();
            hedged.With((ReadPreferenceHedge)null).Should().Be(ReadPreference.Secondary);
            ReadPreference.Primary.Hedge.Should().BeNull();
            ReadPreference.Primary.ToString().Should().Be("{ Mode : Primary }");
            ReadPreference.Primary.Equals((object)null).Should().BeFalse();
            ReadPreference.Primary.Equals((ReadPreference)null).Should().BeFalse();
        }
#pragma warning restore CS0618

        [Fact]
        public void ReadPreference_FromBsonDocument_should_take_and_return_non_null()
        {
            var fromBsonDocument = Method(typeof(ReadPreference), nameof(ReadPreference.FromBsonDocument), typeof(BsonDocument));
            Param(fromBsonDocument, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(fromBsonDocument).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: unguarded (null throws NullReferenceException, unchanged); an empty document is Primary;
            // unknown elements are rejected
            Assert.Throws<NullReferenceException>(() => ReadPreference.FromBsonDocument(null));
            ReadPreference.FromBsonDocument(new BsonDocument()).Should().Be(ReadPreference.Primary);
            Assert.Throws<ArgumentException>(() => ReadPreference.FromBsonDocument(new BsonDocument("other", 1)));
            var subject = ReadPreference.FromBsonDocument(new BsonDocument
            {
                { "mode", "secondary" },
                { "tags", new BsonArray { new BsonDocument("dc", "ny") } },
                { "maxStalenessSeconds", 120 }
            });
            subject.ReadPreferenceMode.Should().Be(ReadPreferenceMode.Secondary);
            subject.TagSets.Should().Equal(new TagSet(new[] { new Tag("dc", "ny") }));
            subject.MaxStaleness.Should().Be(TimeSpan.FromSeconds(120));
        }

        // ---- Collation ----

        [Fact]
        public void Collation_locale_should_be_non_null_and_optional_members_nullable()
        {
            var type = typeof(Collation);
            Property(type, nameof(Collation.Simple)).ReadState.Should().Be(NullabilityState.NotNull);
            var ctor = type.GetConstructors().Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(Collation.Locale)).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { nameof(Collation.Alternate), nameof(Collation.Backwards), nameof(Collation.CaseFirst), nameof(Collation.CaseLevel), nameof(Collation.MaxVariable), nameof(Collation.Normalization), nameof(Collation.NumericOrdering), nameof(Collation.Strength) })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
            var with = Method(type, nameof(Collation.With), ctor.GetParameters().Select(p => p.ParameterType == typeof(string) ? typeof(Optional<string>) : p.ParameterType).ToArray());
            Param(with, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Return(with).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, nameof(Collation.ToBsonDocument))).ReadState.Should().Be(NullabilityState.NotNull);
            AssertEqualsAcceptsNull(type);

            // behavior: the locale guard rejects null (also through With); unset options are null and omitted
            Assert.Throws<ArgumentNullException>(() => new Collation(null)).ParamName.Should().Be("locale");
            Assert.Throws<ArgumentNullException>(() => Collation.Simple.With(locale: new Optional<string>(null))).ParamName.Should().Be("locale");
            var subject = new Collation("en");
            subject.Strength.HasValue.Should().BeFalse();
            subject.ToBsonDocument().Should().Be(new BsonDocument("locale", "en"));
            subject.ToString().Should().Be("{ \"locale\" : \"en\" }");
            var withStrength = subject.With(strength: CollationStrength.Primary);
            withStrength.ToBsonDocument().Should().Be(new BsonDocument { { "locale", "en" }, { "strength", 1 } });
            withStrength.With(strength: null).Should().Be(subject);
            subject.Equals((object)null).Should().BeFalse();
            subject.Equals((Collation)null).Should().BeFalse();
        }

        [Fact]
        public void Collation_FromBsonDocument_should_take_and_return_non_null()
        {
            var fromBsonDocument = Method(typeof(Collation), nameof(Collation.FromBsonDocument), typeof(BsonDocument));
            Param(fromBsonDocument, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(fromBsonDocument).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: unguarded (null throws NullReferenceException, unchanged); a missing locale or an unknown
            // element is rejected
            Assert.Throws<NullReferenceException>(() => Collation.FromBsonDocument(null));
            Assert.Throws<ArgumentException>(() => Collation.FromBsonDocument(new BsonDocument()));
            Assert.Throws<ArgumentException>(() => Collation.FromBsonDocument(new BsonDocument { { "locale", "en" }, { "other", 1 } }));
            Collation.FromBsonDocument(new BsonDocument("locale", "en")).Should().Be(new Collation("en"));
            var document = new BsonDocument { { "locale", "fr" }, { "caseLevel", true }, { "strength", 2 }, { "backwards", false } };
            Collation.FromBsonDocument(document).ToBsonDocument().Should().Be(document);
        }

        // ---- Exceptions ----

        private static readonly Type[] __exceptionTypes =
        [
            typeof(MongoAuthenticationException), typeof(MongoClientException), typeof(MongoCommandException),
            typeof(MongoConfigurationException), typeof(MongoConnectionClosedException), typeof(MongoConnectionException),
            typeof(MongoConnectionPoolPausedException), typeof(MongoCursorNotFoundException), typeof(MongoDuplicateKeyException),
            typeof(MongoException), typeof(MongoExecutionTimeoutException), typeof(MongoIncompatibleDriverException),
            typeof(MongoInternalException), typeof(MongoNodeIsRecoveringException), typeof(MongoNotPrimaryException),
            typeof(MongoProxyConnectionException), typeof(MongoQueryException), typeof(MongoServerException),
            typeof(MongoWriteConcernException)
        ];

        private static ConnectionId CreateConnectionId() =>
            new ConnectionId(new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017)), 2).WithServerValue(3);

        private static void AssertParams(MethodBase method, params NullabilityState[] expected)
        {
            for (var i = 0; i < expected.Length; i++)
            {
                Param(method, i).WriteState.Should().Be(expected[i], $"{method.DeclaringType.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))}) parameter {i}");
            }
        }

        [Fact]
        public void Driver_exceptions_should_have_no_serialization_constructor_or_GetObjectData_override()
        {
            // the 19 Core exceptions carry no ISerializable constructor, no GetObjectData override and no
            // [Serializable] attribute on any TFM, so there is no SerializationInfo parameter to annotate
            foreach (var type in __exceptionTypes)
            {
                type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Should().NotContain(c => c.GetParameters().Any(p => p.ParameterType == typeof(System.Runtime.Serialization.SerializationInfo)), type.Name);
                type.GetMethod("GetObjectData", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Should().BeNull(type.Name);
                type.IsDefined(typeof(SerializableAttribute), inherit: false).Should().BeFalse(type.Name);
            }
        }

        [Fact]
        public void Message_only_exception_constructors_should_accept_null_message_and_inner_exception()
        {
            foreach (var type in new[] { typeof(MongoException), typeof(MongoClientException), typeof(MongoConfigurationException), typeof(MongoInternalException) })
            {
                AssertParams(Constructor(type, typeof(string)), NullabilityState.Nullable);
                AssertParams(Constructor(type, typeof(string), typeof(Exception)), NullabilityState.Nullable, NullabilityState.Nullable);
            }
            AssertParams(Constructor(typeof(MongoConnectionPoolPausedException), typeof(string)), NullabilityState.Nullable);
            AssertParams(Constructor(typeof(MongoProxyConnectionException), typeof(string), typeof(Exception)), NullabilityState.Nullable, NullabilityState.Nullable);

            // behavior: System.Exception substitutes a default message for null and accepts a null inner exception
            Exception[] subjects =
            [
                new MongoException(null), new MongoException(null, null),
                new MongoClientException(null), new MongoClientException(null, null),
                new MongoConfigurationException(null), new MongoConfigurationException(null, null),
                new MongoInternalException(null), new MongoInternalException(null, null),
                new MongoConnectionPoolPausedException(null), new MongoProxyConnectionException(null, null)
            ];
            foreach (var subject in subjects)
            {
                subject.Message.Should().NotBeNull();
                subject.InnerException.Should().BeNull();
            }
            var inner = new InvalidOperationException();
            new MongoException("m", inner).InnerException.Should().BeSameAs(inner);
        }

        [Fact]
        public void MongoException_error_labels_should_be_non_null_and_lookups_should_accept_null()
        {
            var type = typeof(MongoException);
            Property(type, nameof(MongoException.ErrorLabels)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoException.ErrorLabels)).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            AssertParams(Method(type, nameof(MongoException.AddErrorLabel), typeof(string)), NullabilityState.NotNull);
            AssertParams(Method(type, nameof(MongoException.HasErrorLabel), typeof(string)), NullabilityState.Nullable);
            AssertParams(Method(type, nameof(MongoException.RemoveErrorLabel), typeof(string)), NullabilityState.Nullable);

            // behavior: AddErrorLabel guards null and ignores duplicates; HasErrorLabel/RemoveErrorLabel tolerate null
            var subject = new MongoException("m");
            subject.ErrorLabels.Should().BeEmpty();
            Assert.Throws<ArgumentNullException>(() => subject.AddErrorLabel(null)).ParamName.Should().Be("errorLabel");
            subject.HasErrorLabel(null).Should().BeFalse();
            subject.RemoveErrorLabel(null);
            subject.AddErrorLabel("a");
            subject.AddErrorLabel("a");
            subject.ErrorLabels.Should().Equal("a");
            subject.HasErrorLabel("a").Should().BeTrue();
            subject.HasErrorLabel(null).Should().BeFalse();
            subject.RemoveErrorLabel(null);
            subject.ErrorLabels.Should().Equal("a");
            subject.RemoveErrorLabel("a");
            subject.HasErrorLabel("a").Should().BeFalse();
            subject.ErrorLabels.Should().BeEmpty();
        }

        [Fact]
        public void Connection_id_exception_constructors_should_take_a_non_null_connection_id_and_accept_null_message_and_inner_exception()
        {
            foreach (var type in new[] { typeof(MongoServerException), typeof(MongoConnectionException), typeof(MongoAuthenticationException), typeof(MongoExecutionTimeoutException) })
            {
                AssertParams(Constructor(type, typeof(ConnectionId), typeof(string)), NullabilityState.NotNull, NullabilityState.Nullable);
                AssertParams(Constructor(type, typeof(ConnectionId), typeof(string), typeof(Exception)), NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable);
            }
            AssertParams(Constructor(typeof(MongoConnectionClosedException), typeof(ConnectionId)), NullabilityState.NotNull);
            foreach (var type in new[] { typeof(MongoServerException), typeof(MongoConnectionException) })
            {
                Property(type, "ConnectionId").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }
            var addErrorLabels = typeof(MongoServerException).GetMethod("AddErrorLabelsFromCommandResult", BindingFlags.NonPublic | BindingFlags.Static);
            addErrorLabels.Should().NotBeNull();
            AssertParams(addErrorLabels, NullabilityState.NotNull, NullabilityState.Nullable);

            // behavior: the connection id is guarded; message and inner exception may be null
            var connectionId = CreateConnectionId();
            Assert.Throws<ArgumentNullException>(() => new MongoServerException(null, "m")).ParamName.Should().Be("connectionId");
            Assert.Throws<ArgumentNullException>(() => new MongoConnectionException(null, "m")).ParamName.Should().Be("connectionId");
            Assert.Throws<ArgumentNullException>(() => new MongoAuthenticationException(null, "m")).ParamName.Should().Be("connectionId");
            Assert.Throws<ArgumentNullException>(() => new MongoConnectionClosedException(null)).ParamName.Should().Be("connectionId");
            Assert.Throws<ArgumentNullException>(() => new MongoExecutionTimeoutException(null, "m")).ParamName.Should().Be("connectionId");
            MongoException[] subjects =
            [
                new MongoServerException(connectionId, null), new MongoServerException(connectionId, null, null),
                new MongoConnectionException(connectionId, null), new MongoConnectionException(connectionId, null, null),
                new MongoAuthenticationException(connectionId, null), new MongoAuthenticationException(connectionId, null, null),
                new MongoExecutionTimeoutException(connectionId, null), new MongoExecutionTimeoutException(connectionId, null, (Exception)null),
                new MongoConnectionClosedException(connectionId)
            ];
            foreach (var subject in subjects)
            {
                subject.Message.Should().NotBeNull();
                subject.InnerException.Should().BeNull();
                subject.ErrorLabels.Should().BeEmpty();
            }
            new MongoServerException(connectionId, "m").ConnectionId.Should().BeSameAs(connectionId);
            new MongoConnectionException(connectionId, "m").ConnectionId.Should().BeSameAs(connectionId);
            new MongoConnectionException(connectionId, "m").ContainsTimeoutException.Should().BeFalse();
            new MongoConnectionException(connectionId, "m", new TimeoutException()).ContainsTimeoutException.Should().BeTrue();
        }

        [Fact]
        public void MongoCommandException_command_and_result_should_be_nullable()
        {
            var type = typeof(MongoCommandException);
            AssertParams(Constructor(type, typeof(ConnectionId), typeof(string), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable);
            AssertParams(Constructor(type, typeof(ConnectionId), typeof(string), typeof(BsonDocument), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable, NullabilityState.Nullable);
            AssertParams(Constructor(type, typeof(ConnectionId), typeof(string), typeof(BsonDocument), typeof(BsonDocument), typeof(Exception)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable, NullabilityState.Nullable, NullabilityState.Nullable);
            Property(type, nameof(MongoCommandException.Command)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(MongoCommandException.Result)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(MongoCommandException.CodeName)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(MongoCommandException.ErrorMessage)).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: command and result may be null; the result-derived properties then throw
            // NullReferenceException (unchanged)
            var connectionId = CreateConnectionId();
            Assert.Throws<ArgumentNullException>(() => new MongoCommandException(null, "m", null)).ParamName.Should().Be("connectionId");
            var empty = new MongoCommandException(connectionId, null, null, null, null);
            empty.Command.Should().BeNull();
            empty.Result.Should().BeNull();
            empty.ErrorLabels.Should().BeEmpty();
            empty.Message.Should().NotBeNull();
            Assert.Throws<NullReferenceException>(() => empty.Code);
            Assert.Throws<NullReferenceException>(() => empty.CodeName);
            Assert.Throws<NullReferenceException>(() => empty.ErrorMessage);
            new MongoCommandException(connectionId, "m", null).Result.Should().BeNull();
            new MongoCommandException(connectionId, "m", null, null).Result.Should().BeNull();

            var command = new BsonDocument("ping", 1);
            var subject = new MongoCommandException(connectionId, "m", command, new BsonDocument { { "code", 1 }, { "errorLabels", new BsonArray { "L" } } });
            subject.Command.Should().BeSameAs(command);
            subject.Code.Should().Be(1);
            subject.CodeName.Should().BeNull();
            subject.ErrorMessage.Should().Be("Unknown error.");
            subject.HasErrorLabel("L").Should().BeTrue();
            var full = new MongoCommandException(connectionId, "m", command, new BsonDocument { { "code", 2 }, { "codeName", "N" }, { "errmsg", "E" } });
            full.CodeName.Should().Be("N");
            full.ErrorMessage.Should().Be("E");
        }

        [Fact]
        public void MongoNotPrimaryException_and_MongoNodeIsRecoveringException_should_tell_the_truth_about_null()
        {
            AssertParams(Constructor(typeof(MongoNotPrimaryException), typeof(ConnectionId), typeof(BsonDocument), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable);
            AssertParams(Constructor(typeof(MongoNodeIsRecoveringException), typeof(ConnectionId), typeof(BsonDocument), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.NotNull);

            // behavior: a null command is accepted by both (ExceptionMapper passes one); a null result is accepted by
            // MongoNotPrimaryException but MongoNodeIsRecoveringException dereferences it to build the message
            // (NullReferenceException, unchanged)
            var connectionId = CreateConnectionId();
            var notPrimary = new MongoNotPrimaryException(connectionId, null, null);
            notPrimary.Command.Should().BeNull();
            notPrimary.Result.Should().BeNull();
            Assert.Throws<NullReferenceException>(() => new MongoNodeIsRecoveringException(connectionId, null, null));
            var recovering = new MongoNodeIsRecoveringException(connectionId, null, new BsonDocument("code", 91));
            recovering.Command.Should().BeNull();
            recovering.IsShutdownError.Should().BeTrue();
            recovering.Message.Should().Be("Server returned node is recovering error (code = 91).");
        }

        [Fact]
        public void MongoExecutionTimeoutException_result_should_be_nullable()
        {
            var type = typeof(MongoExecutionTimeoutException);
            AssertParams(Constructor(type, typeof(ConnectionId), typeof(string), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable);
            AssertParams(Constructor(type, typeof(ConnectionId), typeof(string), typeof(Exception), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable, NullabilityState.Nullable);
            Property(type, nameof(MongoExecutionTimeoutException.CodeName)).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior: without a result Code is -1 and CodeName is null
            var connectionId = CreateConnectionId();
            var empty = new MongoExecutionTimeoutException(connectionId, "m", (BsonDocument)null);
            empty.Code.Should().Be(-1);
            empty.CodeName.Should().BeNull();
            new MongoExecutionTimeoutException(connectionId, "m", null, null).CodeName.Should().BeNull();
            var subject = new MongoExecutionTimeoutException(connectionId, "m", new BsonDocument { { "code", 50 }, { "codeName", "MaxTimeMSExpired" }, { "errorLabels", new BsonArray { "L" } } });
            subject.Code.Should().Be(50);
            subject.CodeName.Should().Be("MaxTimeMSExpired");
            subject.HasErrorLabel("L").Should().BeTrue();
        }

        [Fact]
        public void MongoQueryException_and_MongoCursorNotFoundException_query_documents_should_be_nullable()
        {
            AssertParams(Constructor(typeof(MongoQueryException), typeof(ConnectionId), typeof(string), typeof(BsonDocument), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable, NullabilityState.Nullable);
            Property(typeof(MongoQueryException), nameof(MongoQueryException.Query)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(MongoQueryException), nameof(MongoQueryException.QueryResult)).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParams(Constructor(typeof(MongoCursorNotFoundException), typeof(ConnectionId), typeof(long), typeof(BsonDocument)),
                NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.Nullable);

            // behavior: the documents are stored as given; MongoCursorNotFoundException passes a null query result and
            // dereferences the connection id to build its message before the base guard (NullReferenceException, unchanged)
            var connectionId = CreateConnectionId();
            Assert.Throws<ArgumentNullException>(() => new MongoQueryException(null, "m", null, null)).ParamName.Should().Be("connectionId");
            var query = new MongoQueryException(connectionId, null, null, null);
            query.Query.Should().BeNull();
            query.QueryResult.Should().BeNull();
            query.Message.Should().NotBeNull();
            Assert.Throws<NullReferenceException>(() => new MongoCursorNotFoundException(null, 1, null));
            var notFound = new MongoCursorNotFoundException(connectionId, 5, null);
            notFound.Query.Should().BeNull();
            notFound.QueryResult.Should().BeNull();
            notFound.CursorId.Should().Be(5);
            notFound.Message.Should().Contain("Cursor 5 not found");
            var document = new BsonDocument("getMore", 5L);
            new MongoCursorNotFoundException(connectionId, 5, document).Query.Should().BeSameAs(document);
        }

        [Fact]
        public void MongoWriteConcernException_should_take_a_non_null_result_and_expose_a_nullable_mapped_exception()
        {
            var type = typeof(MongoWriteConcernException);
            AssertParams(Constructor(type, typeof(ConnectionId), typeof(string), typeof(WriteConcernResult)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.NotNull);
            AssertParams(Constructor(typeof(MongoDuplicateKeyException), typeof(ConnectionId), typeof(string), typeof(WriteConcernResult)),
                NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.NotNull);
            Property(type, nameof(MongoWriteConcernException.WriteConcernResult)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(MongoWriteConcernException.MappedWriteConcernResultException)).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior: a null result is dereferenced before the guard (NullReferenceException, unchanged); the mapped
            // exception is null unless the response carries a writeConcernError document that maps to an exception
            var connectionId = CreateConnectionId();
            Assert.Throws<NullReferenceException>(() => new MongoWriteConcernException(connectionId, "m", null));
            Assert.Throws<NullReferenceException>(() => new MongoDuplicateKeyException(connectionId, "m", null));
            var ok = new WriteConcernResult(new BsonDocument("ok", 1));
            var plain = new MongoWriteConcernException(connectionId, null, ok);
            plain.WriteConcernResult.Should().BeSameAs(ok);
            plain.Result.Should().BeSameAs(ok.Response);
            plain.MappedWriteConcernResultException.Should().BeNull();
            plain.IsWriteConcernErrorOnly().Should().BeFalse();
            new MongoDuplicateKeyException(connectionId, null, ok).MappedWriteConcernResultException.Should().BeNull();
            var unmapped = new BsonDocument
            {
                { "ok", 1 },
                { "writeConcernError", new BsonDocument { { "code", 64 }, { "errmsg", "waiting for replication timed out" }, { "errorLabels", new BsonArray { "L" } } } }
            };
            var unmappedSubject = new MongoWriteConcernException(connectionId, "m", new WriteConcernResult(unmapped));
            unmappedSubject.MappedWriteConcernResultException.Should().BeNull();
            unmappedSubject.IsWriteConcernErrorOnly().Should().BeTrue();
            unmappedSubject.HasErrorLabel("L").Should().BeTrue();
            var mapped = new BsonDocument
            {
                { "ok", 1 },
                { "writeConcernError", new BsonDocument { { "code", 50 }, { "errmsg", "operation exceeded time limit" } } }
            };
            new MongoWriteConcernException(connectionId, "m", new WriteConcernResult(mapped))
                .MappedWriteConcernResultException.Should().BeOfType<MongoExecutionTimeoutException>();
        }

        [Fact]
        public void MongoIncompatibleDriverException_should_take_a_non_null_cluster_description()
        {
            AssertParams(Constructor(typeof(MongoIncompatibleDriverException), typeof(ClusterDescription)), NullabilityState.NotNull);

            // behavior: the message is built from the description (NullReferenceException for null, unchanged)
            Assert.Throws<NullReferenceException>(() => new MongoIncompatibleDriverException(null));
            var clusterId = new ClusterId(1);
            var endPoint = new DnsEndPoint("localhost", 27017);
            var server = new ServerDescription(new ServerId(clusterId, endPoint), endPoint, wireVersionRange: new Range<int>(0, 0), type: ServerType.Standalone);
            var subject = new MongoIncompatibleDriverException(new ClusterDescription(clusterId, false, null, ClusterType.Standalone, [server]));
            subject.Message.Should().StartWith("Server at localhost:27017 reports wire version 0");
            subject.InnerException.Should().BeNull();
        }

        // ---- Cursors and helpers ----

        // The compiler's nullable flag for one position of a member's type (0 oblivious, 1 not annotated, 2 annotated
        // with '?'), falling back to NullableContextAttribute on the member and its declaring types when the per-position
        // NullableAttribute was compressed away. Needed for unconstrained generic positions, where NullabilityInfoContext
        // reports Nullable whether or not '?' was written.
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

        private static byte NullableFlag(PropertyInfo property, int position) =>
            NullableFlag(property.CustomAttributes, property, position);

        private static readonly string[] __orDefaultCursorMethodNames = ["FirstOrDefault", "FirstOrDefaultAsync", "SingleOrDefault", "SingleOrDefaultAsync"];
        private static readonly string[] __documentCursorMethodNames = ["First", "FirstAsync", "Single", "SingleAsync"];

        // every parameter (the 'this' cursor/source and the processors) is non-null; only the *OrDefault results are TDocument?
        private static void AssertCursorExtensions(Type extensionsType)
        {
            var methods = extensionsType.GetMethods(BindingFlags.Public | BindingFlags.Static);
            methods.Should().NotBeEmpty();
            foreach (var method in methods)
            {
                foreach (var parameter in method.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken)))
                {
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"{extensionsType.Name}.{method.Name}({parameter.Name})");
                }

                var isAsync = typeof(Task).IsAssignableFrom(method.ReturnType);
                if (!method.ReturnType.IsGenericParameter)
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"{extensionsType.Name}.{method.Name}");
                }

                if (__orDefaultCursorMethodNames.Contains(method.Name))
                {
                    NullableFlag(method.ReturnParameter, isAsync ? 1 : 0).Should().Be(2, $"{extensionsType.Name}.{method.Name} returns TDocument? (default when empty)");
                }
                else if (__documentCursorMethodNames.Contains(method.Name))
                {
                    NullableFlag(method.ReturnParameter, isAsync ? 1 : 0).Should().Be(1, $"{extensionsType.Name}.{method.Name} returns TDocument");
                }
            }
        }

        private sealed class ListCursorSource<T> : IAsyncCursorSource<T>
        {
            private readonly IReadOnlyList<T> _items;

            public ListCursorSource(IReadOnlyList<T> items) => _items = items;

            public IAsyncCursor<T> ToCursor(CancellationToken cancellationToken = default) => new SingleBatchAsyncCursor<T>(_items);

            public Task<IAsyncCursor<T>> ToCursorAsync(CancellationToken cancellationToken = default) => Task.FromResult<IAsyncCursor<T>>(new SingleBatchAsyncCursor<T>(_items));
        }

        [Fact]
        public void IAsyncCursor_members_should_be_non_null_and_TDocument_should_carry_its_own_nullability()
        {
            var type = typeof(IAsyncCursor<>);
            var current = type.GetProperty("Current");
            __context.Create(current).ReadState.Should().Be(NullabilityState.NotNull);
            NullableFlag(current, 1).Should().Be(1, "Current's elements are TDocument, not TDocument?");
            Return(type.GetMethod("MoveNextAsync")).ReadState.Should().Be(NullabilityState.NotNull);

            // a change stream may have no resume token yet; the post-batch resume token is absent on most batches
            Return(typeof(IChangeStreamCursor<>).GetMethod("GetResumeToken")).ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(ICursorBatchInfo), "PostBatchResumeToken").ReadState.Should().Be(NullabilityState.Nullable);

            // behavior: Current is meaningful after MoveNext returned true (the managed cursors throw before that)
            IAsyncCursor<string> subject = new SingleBatchAsyncCursor<string>(["a", null]);
            Assert.Throws<InvalidOperationException>(() => subject.Current);
            subject.MoveNext().Should().BeTrue();
            subject.Current.Should().Equal("a", null);
            subject.MoveNext().Should().BeFalse();
        }

        [Fact]
        public void IAsyncCursorSource_should_return_non_null_cursors()
        {
            var type = typeof(IAsyncCursorSource<>);
            Return(type.GetMethod("ToCursor")).ReadState.Should().Be(NullabilityState.NotNull);
            var toCursorAsync = Return(type.GetMethod("ToCursorAsync"));
            toCursorAsync.ReadState.Should().Be(NullabilityState.NotNull);
            toCursorAsync.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public async Task IAsyncCursorExtensions_should_take_a_non_null_cursor_and_return_nullable_only_for_OrDefault()
        {
            AssertCursorExtensions(typeof(IAsyncCursorExtensions));

            // behavior (in-memory cursors, no server)
            static IAsyncCursor<string> Cursor(params string[] items) => new SingleBatchAsyncCursor<string>(items);
            Cursor().FirstOrDefault().Should().BeNull();
            (await Cursor().FirstOrDefaultAsync()).Should().BeNull();
            Cursor().SingleOrDefault().Should().BeNull();
            (await Cursor().SingleOrDefaultAsync()).Should().BeNull();
            Cursor("a", "b").FirstOrDefault().Should().Be("a");
            Cursor("a").SingleOrDefault().Should().Be("a");
            Cursor("a").First().Should().Be("a");
            Assert.Throws<InvalidOperationException>(() => Cursor().First());
            Cursor().Any().Should().BeFalse();
            Cursor().ToList().Should().BeEmpty();
            (await Cursor("a", null).ToListAsync()).Should().Equal("a", null);

            IAsyncCursor<string> nullCursor = null;
            Assert.Throws<ArgumentNullException>(() => nullCursor.FirstOrDefault()).ParamName.Should().Be("cursor");
            (await Assert.ThrowsAsync<ArgumentNullException>(() => nullCursor.FirstOrDefaultAsync())).ParamName.Should().Be("cursor");
            Assert.Throws<ArgumentNullException>(() => nullCursor.ToList()).ParamName.Should().Be("source");
            (await Assert.ThrowsAsync<ArgumentNullException>(() => nullCursor.ToListAsync())).ParamName.Should().Be("source");
            Assert.Throws<ArgumentNullException>(() => nullCursor.ToEnumerable()).ParamName.Should().Be("cursor");
            (await Assert.ThrowsAsync<ArgumentNullException>(() => nullCursor.ForEachAsync(_ => { }))).ParamName.Should().Be("source");

            // a null processor throws after the cursor (whose ownership was taken) has been disposed
            var cursor = Cursor("a");
            (await Assert.ThrowsAsync<ArgumentNullException>(() => cursor.ForEachAsync((Action<string>)null))).ParamName.Should().Be("processor");
            Assert.Throws<ObjectDisposedException>(() => cursor.MoveNext());
        }

        [Fact]
        public async Task IAsyncCursorSourceExtensions_should_take_a_non_null_source_and_return_nullable_only_for_OrDefault()
        {
            AssertCursorExtensions(typeof(IAsyncCursorSourceExtensions));

            // behavior (in-memory cursor source, no server)
            static IAsyncCursorSource<string> Source(params string[] items) => new ListCursorSource<string>(items);
            Source().FirstOrDefault().Should().BeNull();
            (await Source().FirstOrDefaultAsync()).Should().BeNull();
            Source().SingleOrDefault().Should().BeNull();
            (await Source().SingleOrDefaultAsync()).Should().BeNull();
            Source("a").FirstOrDefault().Should().Be("a");
            (await Source("a").AnyAsync()).Should().BeTrue();
            Source().ToList().Should().BeEmpty();
            (await Source("a", "b").ToListAsync()).Should().Equal("a", "b");

            IAsyncCursorSource<string> nullSource = null;
            Assert.Throws<ArgumentNullException>(() => nullSource.FirstOrDefault()).ParamName.Should().Be("source");
            (await Assert.ThrowsAsync<ArgumentNullException>(() => nullSource.SingleOrDefaultAsync())).ParamName.Should().Be("source");
            Assert.Throws<ArgumentNullException>(() => nullSource.ToEnumerable()).ParamName.Should().Be("source");
            (await Assert.ThrowsAsync<ArgumentNullException>(() => Source("a").ForEachAsync((Func<string, Task>)null))).ParamName.Should().Be("processor");
        }

        [Fact]
        public async Task BatchTransformingAsyncCursor_should_take_non_null_arguments_and_require_MoveNext_before_Current()
        {
            var type = typeof(BatchTransformingAsyncCursor<,>);
            AssertParams(type.GetConstructors().Single(), NullabilityState.NotNull, NullabilityState.NotNull);
            Property(type, "Current").ReadState.Should().Be(NullabilityState.NotNull);
            __context.Create(type.GetField("_current", BindingFlags.NonPublic | BindingFlags.Instance)).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior
            Func<IEnumerable<int>, IEnumerable<string>> transformer = batch => batch.Where(x => x != 2).Select(x => x.ToString());
            Assert.Throws<ArgumentNullException>(() => new BatchTransformingAsyncCursor<int, string>(null, transformer)).ParamName.Should().Be("wrapped");
            Assert.Throws<ArgumentNullException>(() => new BatchTransformingAsyncCursor<int, string>(new SingleBatchAsyncCursor<int>([1]), null)).ParamName.Should().Be("transformer");

            IAsyncCursor<string> subject = new BatchTransformingAsyncCursor<int, string>(new SingleBatchAsyncCursor<int>([1, 2, 3]), transformer);
            Assert.Throws<InvalidOperationException>(() => subject.Current);
            subject.MoveNext().Should().BeTrue();
            subject.Current.Should().Equal("1", "3");
            subject.MoveNext().Should().BeFalse();
            subject.Current.Should().Equal("1", "3"); // the last batch is kept after the end
            subject.Dispose();
            subject.Dispose();
            Assert.Throws<ObjectDisposedException>(() => subject.Current);

            // a batch that transforms to nothing is skipped, but Current then holds that empty batch
            IAsyncCursor<string> empty = new BatchTransformingAsyncCursor<int, string>(new SingleBatchAsyncCursor<int>([2]), transformer);
            (await empty.MoveNextAsync()).Should().BeFalse();
            empty.Current.Should().BeEmpty();
            await empty.DisposeAsync();
            await empty.DisposeAsync();
            Assert.Throws<ObjectDisposedException>(() => empty.Current);
        }

        [Fact]
        public async Task DeferredAsyncCursor_should_take_non_null_delegates_and_keep_a_nullable_inner_cursor()
        {
            var type = typeof(DeferredAsyncCursor<>);
            AssertParams(type.GetConstructors().Single(), NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.NotNull);
            Property(type, "Current").ReadState.Should().Be(NullabilityState.NotNull);
            __context.Create(type.GetField("_cursor", BindingFlags.NonPublic | BindingFlags.Instance)).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior
            var inner = new SingleBatchAsyncCursor<string>(["a"]);
            Func<CancellationToken, IAsyncCursor<string>> execute = _ => inner;
            Func<CancellationToken, Task<IAsyncCursor<string>>> executeAsync = _ => Task.FromResult<IAsyncCursor<string>>(inner);
            Assert.Throws<ArgumentNullException>(() => new DeferredAsyncCursor<string>(null, execute, executeAsync)).ParamName.Should().Be("disposeAction");
            Assert.Throws<ArgumentNullException>(() => new DeferredAsyncCursor<string>(() => { }, null, executeAsync)).ParamName.Should().Be("execute");
            Assert.Throws<ArgumentNullException>(() => new DeferredAsyncCursor<string>(() => { }, execute, null)).ParamName.Should().Be("executeAsync");

            var disposeCount = 0;
            var subject = new DeferredAsyncCursor<string>(() => disposeCount++, execute, executeAsync);
            Assert.Throws<InvalidOperationException>(() => subject.Current); // not started: no inner cursor yet
            subject.MoveNext(CancellationToken.None).Should().BeTrue();
            subject.Current.Should().Equal("a");
            subject.Dispose();
            subject.Dispose();
            disposeCount.Should().Be(1);
            Assert.Throws<ObjectDisposedException>(() => inner.MoveNext(CancellationToken.None)); // the inner cursor was disposed
            Assert.Throws<ObjectDisposedException>(() => subject.Current);

            // disposing before the first MoveNext (no inner cursor) runs only the dispose action
            var neverStarted = new DeferredAsyncCursor<string>(
                () => disposeCount++,
                _ => throw new InvalidOperationException("not executed"),
                _ => throw new InvalidOperationException("not executed"));
            await neverStarted.DisposeAsync();
            await neverStarted.DisposeAsync();
            disposeCount.Should().Be(2);

            var asyncInner = new SingleBatchAsyncCursor<string>(["b"]);
            var asyncSubject = new DeferredAsyncCursor<string>(() => { }, _ => asyncInner, _ => Task.FromResult<IAsyncCursor<string>>(asyncInner));
            (await asyncSubject.MoveNextAsync(CancellationToken.None)).Should().BeTrue();
            asyncSubject.Current.Should().Equal("b");
            await asyncSubject.DisposeAsync();
            Assert.Throws<ObjectDisposedException>(() => asyncInner.MoveNext(CancellationToken.None));
            Assert.Throws<ObjectDisposedException>(() => asyncSubject.Current);
        }

        [Fact]
        public void SingleBatchAsyncCursor_should_take_a_non_null_batch()
        {
            var type = typeof(SingleBatchAsyncCursor<>);
            AssertParams(type.GetConstructors().Single(), NullabilityState.NotNull);
            Property(type, "Current").ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            Assert.Throws<ArgumentNullException>(() => new SingleBatchAsyncCursor<string>(null)).ParamName.Should().Be("current");
            var subject = new SingleBatchAsyncCursor<string>([]);
            subject.Dispose();
            subject.Dispose();
            Assert.Throws<ObjectDisposedException>(() => subject.Current);
        }

        [Fact]
        public void IMongoQueryableForwarder_OrDefault_results_should_be_nullable()
        {
            var type = typeof(IMongoQueryableForwarder<>);
            Return(type.GetMethod("AnyAsync")).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var (name, expected) in new[] { ("FirstAsync", 1), ("SingleAsync", 1), ("FirstOrDefaultAsync", 2), ("SingleOrDefaultAsync", 2) })
            {
                var returnParameter = type.GetMethod(name).ReturnParameter;
                NullableFlag(returnParameter, 0).Should().Be(1, $"{name} returns a non-null Task");
                NullableFlag(returnParameter, 1).Should().Be((byte)expected, $"{name} result");
            }
        }

        [Fact]
        public void ChannelPinningHelper_and_TransactionHelper_should_tell_the_truth_about_null()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var pinningMethods = typeof(ChannelPinningHelper).GetMethods(flags);
            foreach (var method in pinningMethods.Where(m => m.Name.StartsWith("Create") || m.Name == "PinChannellIfRequired"))
            {
                foreach (var parameter in method.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name}({parameter.Name})");
                }

                if (method.ReturnType != typeof(void))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
                }
            }

            // the private predicates use null-conditional access: null is accepted and yields false
            var predicates = pinningMethods.Where(m => m.Name is "IsInLoadBalancedMode" or "IsChannelPinned").ToList();
            predicates.Should().HaveCount(4);
            foreach (var predicate in predicates)
            {
                Param(predicate, 0).WriteState.Should().Be(NullabilityState.Nullable, $"{predicate.Name}({predicate.GetParameters()[0].ParameterType.Name})");
                ((bool)predicate.Invoke(null, [null])).Should().BeFalse();
            }

            var unpinOnCommandException = typeof(TransactionHelper).GetMethod("UnpinServerIfNeededOnCommandException", flags);
            var unpinOnRetryableCommitException = typeof(TransactionHelper).GetMethod("UnpinServerIfNeededOnRetryableCommitException", flags);
            AssertParams(unpinOnCommandException, NullabilityState.NotNull, NullabilityState.Nullable);
            AssertParams(unpinOnRetryableCommitException, NullabilityState.NotNull, NullabilityState.Nullable);

            // behavior: a null exception (the 'is MongoException' test fails) never unpins
            var server = new Mock<IServer>().Object;
            var transaction = new CoreTransaction(1, new TransactionOptions()) { PinnedServer = server };
            var session = new Mock<ICoreSession>();
            session.SetupGet(s => s.IsInTransaction).Returns(true);
            session.SetupGet(s => s.CurrentTransaction).Returns(transaction);
            TransactionHelper.UnpinServerIfNeededOnCommandException(session.Object, null);
            TransactionHelper.UnpinServerIfNeededOnRetryableCommitException(transaction, null);
            transaction.PinnedServer.Should().BeSameAs(server);

            var labelled = new MongoClientException("m");
            labelled.AddErrorLabel("UnknownTransactionCommitResult");
            TransactionHelper.UnpinServerIfNeededOnRetryableCommitException(transaction, labelled);
            transaction.PinnedServer.Should().BeNull();
        }

        // ---- Change streams ----

        private static T DeserializeJson<T>(IBsonSerializer<T> serializer, string json)
        {
            using var reader = new JsonReader(json);
            var context = BsonDeserializationContext.CreateRoot(reader);
            return serializer.Deserialize(context);
        }

        private static string SerializeToJson<T>(IBsonSerializer<T> serializer, T value)
        {
            using var textWriter = new StringWriter();
            using var writer = new JsonWriter(textWriter);
            var context = BsonSerializationContext.CreateRoot(writer);
            serializer.Serialize(context, value);
            return textWriter.ToString();
        }

        // a type's own NullableAttribute describes its base type: position 0 is the base type, 1.. its type arguments
        private static byte BaseTypeFlag(Type type, int position) =>
            NullableFlag(type.CustomAttributes, type, position);

        private static ChangeStreamDocument<BsonDocument> DeserializeChange(string json) =>
            DeserializeJson(new ChangeStreamDocumentSerializer<BsonDocument>(BsonDocumentSerializer.Instance), json);

        private static readonly string[] __changeStreamDocumentNullableMembers =
        [
            "ClusterTime", "CollectionNamespace", "DatabaseNamespace", "DocumentKey", "OperationDescription", "RenameTo", "ResumeToken", "SplitEvent", "UpdateDescription"
        ];

        [Fact]
        public void ChangeStreamDocument_members_that_can_be_absent_should_be_nullable()
        {
            var type = typeof(ChangeStreamDocument<>);
            foreach (var name in __changeStreamDocumentNullableMembers)
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            Property(type, "BackingDocument").ReadState.Should().Be(NullabilityState.NotNull);
            // default(TDocument) when the element is absent or BSON null
            NullableFlag(type.GetProperty("FullDocument"), 0).Should().Be(2, "FullDocument is TDocument?");
            NullableFlag(type.GetProperty("FullDocumentBeforeChange"), 0).Should().Be(2, "FullDocumentBeforeChange is TDocument?");
            AssertParams(type.GetConstructors().Single(), NullabilityState.NotNull, NullabilityState.NotNull);

            // behavior: the guards reject null
            Assert.Throws<ArgumentNullException>(() => new ChangeStreamDocument<BsonDocument>(null, BsonDocumentSerializer.Instance)).ParamName.Should().Be("backingDocument");
            Assert.Throws<ArgumentNullException>(() => new ChangeStreamDocument<BsonDocument>(new BsonDocument(), null)).ParamName.Should().Be("documentSerializer");

            // behavior: an empty document has none of the members
            var empty = DeserializeChange("{ }");
            foreach (var name in __changeStreamDocumentNullableMembers.Concat(["FullDocument", "FullDocumentBeforeChange", "CollectionUuid", "WallTime"]))
            {
                typeof(ChangeStreamDocument<BsonDocument>).GetProperty(name).GetValue(empty).Should().BeNull(name);
            }

            empty.OperationType.Should().Be((ChangeStreamOperationType)(-1));
            empty.BackingDocument.Should().Be(new BsonDocument());
        }

        [Fact]
        public void ChangeStreamDocument_members_should_be_null_exactly_when_the_event_omits_them()
        {
            // insert (with lsid/txnNumber, which are not exposed as members)
            var insert = DeserializeChange("{ _id : { _data : '1' }, operationType : 'insert', clusterTime : Timestamp(1, 2), wallTime : ISODate('2026-01-01T00:00:00Z'), ns : { db : 'db', coll : 'c' }, documentKey : { _id : 1 }, fullDocument : { _id : 1, x : 1 }, lsid : { id : 1 }, txnNumber : NumberLong(5) }");
            insert.OperationType.Should().Be(ChangeStreamOperationType.Insert);
            insert.ResumeToken.Should().Be(new BsonDocument("_data", "1"));
            insert.ClusterTime.Should().Be(new BsonTimestamp(1, 2));
            insert.WallTime.Should().HaveValue();
            insert.CollectionNamespace.FullName.Should().Be("db.c");
            insert.DatabaseNamespace.DatabaseName.Should().Be("db");
            insert.DocumentKey.Should().Be(new BsonDocument("_id", 1));
            insert.FullDocument.Should().Be(BsonDocument.Parse("{ _id : 1, x : 1 }"));
            insert.FullDocumentBeforeChange.Should().BeNull();
            insert.UpdateDescription.Should().BeNull();
            insert.RenameTo.Should().BeNull();
            insert.OperationDescription.Should().BeNull();
            insert.SplitEvent.Should().BeNull();
            insert.CollectionUuid.Should().NotHaveValue();
            insert.BackingDocument["txnNumber"].Should().Be(new BsonInt64(5));

            // update without fullDocument
            var update = DeserializeChange("{ _id : { _data : '2' }, operationType : 'update', ns : { db : 'db', coll : 'c' }, documentKey : { _id : 1 }, updateDescription : { updatedFields : { x : 2 }, removedFields : [] } }");
            update.UpdateDescription.UpdatedFields.Should().Be(new BsonDocument("x", 2));
            update.UpdateDescription.RemovedFields.Should().BeEmpty();
            update.UpdateDescription.TruncatedArrays.Should().BeNull();
            update.UpdateDescription.DisambiguatedPaths.Should().BeNull();
            update.FullDocument.Should().BeNull();
            update.FullDocumentBeforeChange.Should().BeNull();
            update.ClusterTime.Should().BeNull();

            // update with updateLookup on a deleted document (fullDocument : null) and a pre-image
            var lookup = DeserializeChange("{ _id : { _data : '3' }, operationType : 'update', ns : { db : 'db', coll : 'c' }, documentKey : { _id : 1 }, updateDescription : { updatedFields : { }, removedFields : ['y'], truncatedArrays : [], disambiguatedPaths : { } }, fullDocument : null, fullDocumentBeforeChange : { _id : 1, y : 1 } }");
            lookup.FullDocument.Should().BeNull();
            lookup.FullDocumentBeforeChange.Should().Be(BsonDocument.Parse("{ _id : 1, y : 1 }"));
            lookup.UpdateDescription.TruncatedArrays.Should().NotBeNull();
            lookup.UpdateDescription.DisambiguatedPaths.Should().NotBeNull();

            // replace
            DeserializeChange("{ _id : { _data : '4' }, operationType : 'replace', ns : { db : 'db', coll : 'c' }, documentKey : { _id : 1 }, fullDocument : { _id : 1 } }")
                .FullDocument.Should().Be(new BsonDocument("_id", 1));

            // delete
            var delete = DeserializeChange("{ _id : { _data : '5' }, operationType : 'delete', ns : { db : 'db', coll : 'c' }, documentKey : { _id : 1 } }");
            delete.DocumentKey.Should().NotBeNull();
            delete.FullDocument.Should().BeNull();
            delete.UpdateDescription.Should().BeNull();

            // rename (showExpandedEvents)
            var rename = DeserializeChange("{ _id : { _data : '6' }, operationType : 'rename', ns : { db : 'db', coll : 'c' }, to : { db : 'db', coll : 'd' }, operationDescription : { to : { db : 'db', coll : 'd' } } }");
            rename.RenameTo.FullName.Should().Be("db.d");
            rename.OperationDescription.Should().NotBeNull();
            rename.DocumentKey.Should().BeNull();
            rename.FullDocument.Should().BeNull();

            // drop and dropDatabase: no documentKey; dropDatabase has no collection
            DeserializeChange("{ _id : { _data : '7' }, operationType : 'drop', ns : { db : 'db', coll : 'c' } }").DocumentKey.Should().BeNull();
            var dropDatabase = DeserializeChange("{ _id : { _data : '8' }, operationType : 'dropDatabase', ns : { db : 'db' } }");
            dropDatabase.CollectionNamespace.Should().BeNull();
            dropDatabase.DatabaseNamespace.DatabaseName.Should().Be("db");

            // invalidate: no namespace at all
            var invalidate = DeserializeChange("{ _id : { _data : '9' }, operationType : 'invalidate', clusterTime : Timestamp(1, 3) }");
            invalidate.CollectionNamespace.Should().BeNull();
            invalidate.DatabaseNamespace.Should().BeNull();
            invalidate.DocumentKey.Should().BeNull();
            invalidate.UpdateDescription.Should().BeNull();
            invalidate.RenameTo.Should().BeNull();
            invalidate.FullDocument.Should().BeNull();

            // a split event fragment
            var split = DeserializeChange("{ _id : { _data : '10' }, operationType : 'insert', ns : { db : 'db', coll : 'c' }, splitEvent : { fragment : 1, of : 2 } }");
            split.SplitEvent.Fragment.Should().Be(1);
            split.SplitEvent.Of.Should().Be(2);
            split.FullDocument.Should().BeNull();

            // a TDocument other than BsonDocument reads FullDocument through the member serializer: default when absent or BSON null
            var stringSerializer = new ChangeStreamDocumentSerializer<string>(StringSerializer.Instance);
            DeserializeJson(stringSerializer, "{ fullDocument : 'a' }").FullDocument.Should().Be("a");
            DeserializeJson(stringSerializer, "{ fullDocument : null }").FullDocument.Should().BeNull();
            DeserializeJson(stringSerializer, "{ }").FullDocumentBeforeChange.Should().BeNull();
        }

        [Fact]
        public void ChangeStreamUpdateDescription_should_require_updated_and_removed_fields_and_accept_null_optional_members()
        {
            var type = typeof(ChangeStreamUpdateDescription);
            AssertParams(Constructor(type, typeof(BsonDocument), typeof(string[])), NullabilityState.NotNull, NullabilityState.NotNull);
            AssertParams(Constructor(type, typeof(BsonDocument), typeof(string[]), typeof(BsonArray)), NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.Nullable);
            AssertParams(Constructor(type, typeof(BsonDocument), typeof(string[]), typeof(BsonArray), typeof(BsonDocument)), NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable);
            Property(type, nameof(ChangeStreamUpdateDescription.UpdatedFields)).ReadState.Should().Be(NullabilityState.NotNull);
            var removedFields = Property(type, nameof(ChangeStreamUpdateDescription.RemovedFields));
            removedFields.ReadState.Should().Be(NullabilityState.NotNull);
            removedFields.ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(ChangeStreamUpdateDescription.TruncatedArrays)).ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, nameof(ChangeStreamUpdateDescription.DisambiguatedPaths)).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: the guards reject null updated/removed fields; the optional members accept null
            Assert.Throws<ArgumentNullException>(() => new ChangeStreamUpdateDescription(null, [])).ParamName.Should().Be("updatedFields");
            Assert.Throws<ArgumentNullException>(() => new ChangeStreamUpdateDescription(new BsonDocument(), null)).ParamName.Should().Be("removedFields");
            var subject = new ChangeStreamUpdateDescription(new BsonDocument("x", 1), ["y"], null, null);
            subject.TruncatedArrays.Should().BeNull();
            subject.DisambiguatedPaths.Should().BeNull();
            subject.Equals(null).Should().BeFalse();
            var other = new ChangeStreamUpdateDescription(new BsonDocument("x", 1), ["y"]);
            subject.Equals(other).Should().BeTrue();
            subject.GetHashCode().Should().Be(other.GetHashCode());
        }

        [Fact]
        public void ChangeStreamSplitEvent_should_keep_its_value_members()
        {
            var subject = new ChangeStreamSplitEvent(1, 2);
            subject.Fragment.Should().Be(1);
            subject.Of.Should().Be(2);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ChangeStreamSplitEvent(0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ChangeStreamSplitEvent(1, 0));
        }

        [Fact]
        public void ChangeStream_serializers_should_declare_nullable_values_where_BSON_null_maps_to_null()
        {
            BaseTypeFlag(typeof(ChangeStreamDocumentSerializer<>), 1).Should().Be(2, "ChangeStreamDocument<TDocument>?");
            BaseTypeFlag(typeof(ChangeStreamDocumentSerializer<>), 2).Should().Be(1, "TDocument carries its own nullability");
            foreach (var type in new[] { typeof(ChangeStreamDocumentCollectionNamespaceSerializer), typeof(ChangeStreamDocumentDatabaseNamespaceSerializer), typeof(ChangeStreamSplitEventSerializer), typeof(ChangeStreamUpdateDescriptionSerializer) })
            {
                BaseTypeFlag(type, 1).Should().Be(2, type.Name);
                Property(type, "Instance").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            Property(typeof(ChangeStreamOperationTypeSerializer), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            __context.Create(typeof(ChangeStreamNamespaceTypeSerializer).GetField("Instance")).ReadState.Should().Be(NullabilityState.NotNull);

            var documentSerializerType = typeof(ChangeStreamDocumentSerializer<BsonDocument>);
            Param(Constructor(documentSerializerType, typeof(IBsonSerializer<BsonDocument>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(documentSerializerType, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(documentSerializerType, "Deserialize", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs))).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior: BSON null <-> null for every class serializer (inherited from the bases)
            var documentSerializer = new ChangeStreamDocumentSerializer<BsonDocument>(BsonDocumentSerializer.Instance);
            Assert.Throws<ArgumentNullException>(() => new ChangeStreamDocumentSerializer<BsonDocument>(null)).ParamName.Should().Be("documentSerializer");
            documentSerializer.Equals(null).Should().BeFalse();
            DeserializeJson(documentSerializer, "null").Should().BeNull();
            SerializeToJson(documentSerializer, null).Should().Be("null");
            SerializeToJson(documentSerializer, DeserializeChange("{ operationType : 'drop' }")).Should().Be("{ \"operationType\" : \"drop\" }");

            DeserializeJson(ChangeStreamUpdateDescriptionSerializer.Instance, "null").Should().BeNull();
            SerializeToJson(ChangeStreamUpdateDescriptionSerializer.Instance, null).Should().Be("null");
            SerializeToJson(ChangeStreamUpdateDescriptionSerializer.Instance, new ChangeStreamUpdateDescription(new BsonDocument(), [])).Should().Be("{ \"updatedFields\" : { }, \"removedFields\" : [] }");
            // a document missing updatedFields/removedFields reaches the constructor's guard
            Assert.Throws<ArgumentNullException>(() => DeserializeJson(ChangeStreamUpdateDescriptionSerializer.Instance, "{ removedFields : [] }")).ParamName.Should().Be("updatedFields");
            Assert.Throws<ArgumentNullException>(() => DeserializeJson(ChangeStreamUpdateDescriptionSerializer.Instance, "{ updatedFields : { } }")).ParamName.Should().Be("removedFields");
            Assert.Throws<ArgumentNullException>(() => DeserializeJson(ChangeStreamUpdateDescriptionSerializer.Instance, "{ updatedFields : { }, removedFields : null }")).ParamName.Should().Be("removedFields");

            DeserializeJson(ChangeStreamSplitEventSerializer.Instance, "null").Should().BeNull();
            SerializeToJson(ChangeStreamSplitEventSerializer.Instance, null).Should().Be("null");
            SerializeToJson(ChangeStreamSplitEventSerializer.Instance, new ChangeStreamSplitEvent(1, 2)).Should().Be("{ \"fragment\" : 1, \"of\" : 2 }");

            DeserializeJson(ChangeStreamOperationTypeSerializer.Instance, "\"rename\"").Should().Be(ChangeStreamOperationType.Rename);
            DeserializeJson(ChangeStreamOperationTypeSerializer.Instance, "\"unknown\"").Should().Be((ChangeStreamOperationType)(-1));
            SerializeToJson(ChangeStreamOperationTypeSerializer.Instance, ChangeStreamOperationType.Rename).Should().Be("\"rename\"");
        }

        [Fact]
        public void ChangeStream_namespace_serializers_should_return_null_for_an_incomplete_namespace()
        {
            foreach (var type in new[] { typeof(ChangeStreamDocumentCollectionNamespaceSerializer), typeof(ChangeStreamDocumentDatabaseNamespaceSerializer) })
            {
                var tryGet = Method(type, "TryGetMemberSerializationInfo", typeof(string), typeof(BsonSerializationInfo).MakeByRefType());
                AssertParams(tryGet, NullabilityState.NotNull, NullabilityState.Nullable);
                Attribute<NotNullWhenAttribute>(tryGet.GetParameters()[1]).ReturnValue.Should().BeTrue();
                Return(Method(type, "Deserialize", typeof(BsonDeserializationContext), typeof(BsonDeserializationArgs))).ReadState.Should().Be(NullabilityState.Nullable, type.Name);
            }

            // behavior
            var collectionSerializer = ChangeStreamDocumentCollectionNamespaceSerializer.Instance;
            DeserializeJson(collectionSerializer, "{ db : 'db', coll : 'c', extra : 1 }").FullName.Should().Be("db.c");
            DeserializeJson(collectionSerializer, "{ db : 'db' }").Should().BeNull();
            DeserializeJson(collectionSerializer, "{ db : 'db', coll : '' }").Should().BeNull();
            SerializeToJson(collectionSerializer, null).Should().Be("null");
            SerializeToJson(collectionSerializer, new CollectionNamespace("db", "c")).Should().Be("{ \"db\" : \"db\", \"coll\" : \"c\" }");
            collectionSerializer.TryGetMemberSerializationInfo("CollectionName", out var info).Should().BeTrue();
            info.ElementName.Should().Be("coll");
            info.Serializer.Should().BeSameAs(StringSerializer.Instance);
            collectionSerializer.TryGetMemberSerializationInfo("Other", out info).Should().BeFalse();
            info.Should().BeNull();

            var databaseSerializer = ChangeStreamDocumentDatabaseNamespaceSerializer.Instance;
            DeserializeJson(databaseSerializer, "{ db : 'db', coll : 'c' }").DatabaseName.Should().Be("db");
            DeserializeJson(databaseSerializer, "{ coll : 'c' }").Should().BeNull();
            DeserializeJson(databaseSerializer, "{ db : ' ' }").Should().BeNull();
            SerializeToJson(databaseSerializer, null).Should().Be("null");
            SerializeToJson(databaseSerializer, new DatabaseNamespace("db")).Should().Be("{ \"db\" : \"db\" }");
            databaseSerializer.TryGetMemberSerializationInfo("DatabaseName", out info).Should().BeTrue();
            info.ElementName.Should().Be("db");
            info.Serializer.Should().BeSameAs(StringSerializer.Instance);
            databaseSerializer.TryGetMemberSerializationInfo("Other", out info).Should().BeFalse();
            info.Should().BeNull();
        }
    }
}
#endif
