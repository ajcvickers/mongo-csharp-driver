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
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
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
    }
}
#endif
