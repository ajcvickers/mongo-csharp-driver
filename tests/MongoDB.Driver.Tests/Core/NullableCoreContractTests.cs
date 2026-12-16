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
using System.Linq;
using System.Net;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Misc;
using MongoDB.Driver.Core.Servers;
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
    }
}
#endif
