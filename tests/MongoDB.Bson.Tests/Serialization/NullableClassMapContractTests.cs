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
using System.Linq.Expressions;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Bson.Serialization.IdGenerators;
using MongoDB.Bson.Serialization.Options;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Bson.TestHelpers;
using Xunit;

namespace MongoDB.Bson.Tests.Serialization
{
    // Contract tests for the nullable rollout of class maps, conventions, attributes and registries/providers:
    // annotations that encode a deliberate decision must be visible to consumers through reflection.
    // some of these tests resolve the shared List<object> serializer, so the fixture must replace the ObjectSerializer first
    [Collection(RegisterObjectSerializerFixture.CollectionName)]
    public class NullableClassMapContractTests
    {
        private static readonly NullabilityInfoContext s_context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            s_context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            s_context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(property);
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

        private static MethodInfo GenericMethod(Type type, string name, int parameterCount)
        {
            var method = type.GetMethods().SingleOrDefault(m => m.Name == name && m.IsGenericMethodDefinition && m.GetParameters().Length == parameterCount);
            method.Should().NotBeNull($"{type.Name}.{name}<T> with {parameterCount} parameter(s) should exist");
            return method;
        }

        private static IBsonSerializationDomain CreateDomain() =>
            BsonSerializationDomain.CreateWithDefaultConfiguration("NullableClassMapContractTests");

        public class GenericHolder<T>
        {
        }

        public class ClassWithCreator
        {
            public ClassWithCreator(int x)
            {
                X = x;
            }

            public int X { get; }
        }

        public class C
        {
            public int Id { get; set; }
            public string Name { get; set; }
        }

        public struct StructWithoutIEquatable
        {
            public int Value;
        }

        private sealed class NullReturningProvider : IBsonSerializationProvider
        {
            public IBsonSerializer GetSerializer(Type type) => null;
        }

        private sealed class RecordingConvention : ConventionBase, IClassMapConvention, IMemberMapConvention, ICreatorMapConvention, IPostProcessingConvention
        {
            public List<object> Received { get; } = new List<object>();

            public void Apply(BsonClassMap classMap) => Received.Add(classMap);
            public void Apply(BsonMemberMap memberMap) => Received.Add(memberMap);
            public void Apply(BsonCreatorMap creatorMap) => Received.Add(creatorMap);
            public void PostProcess(BsonClassMap classMap) => Received.Add(classMap);
        }

        // ---- IBsonSerializationProvider / IRegistryAwareBsonSerializationProvider ----

        [Fact]
        public void IBsonSerializationProvider_GetSerializer_should_return_nullable()
        {
            var getSerializer = Method(typeof(IBsonSerializationProvider), "GetSerializer", typeof(Type));
            Return(getSerializer).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);

            var registryAware = Method(typeof(IRegistryAwareBsonSerializationProvider), "GetSerializer", typeof(Type), typeof(IBsonSerializerRegistry));
            Return(registryAware).ReadState.Should().Be(NullabilityState.Nullable);
            Param(registryAware, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(registryAware, 1).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Providers_should_return_null_for_unhandled_types_and_reject_null_type()
        {
            var domain = CreateDomain();
            var registry = domain.SerializerRegistry;
            var providers = new (IRegistryAwareBsonSerializationProvider Provider, Type Unhandled)[]
            {
                (new AttributedSerializationProvider(), typeof(C)),
                (new BsonClassMapSerializationProvider(domain), typeof(int)),
                (new BsonObjectModelSerializationProvider(), typeof(int)),
                (new CollectionsSerializationProvider(), typeof(int)),
                (new DiscriminatedInterfaceSerializationProvider(), typeof(int)),
                (new PrimitiveSerializationProvider(), typeof(C)),
                (new TypeMappingSerializationProvider(), typeof(C))
            };

            foreach (var (provider, unhandled) in providers)
            {
                var name = provider.GetType().Name;
                provider.GetSerializer(unhandled, registry).Should().BeNull(name);
                provider.GetSerializer(unhandled).Should().BeNull(name);
                Assert.Throws<ArgumentNullException>(() => provider.GetSerializer(null, registry)).ParamName.Should().Be("type", name);
            }

            new PrimitiveSerializationProvider().GetSerializer(typeof(int), registry).Should().NotBeNull();
        }

        [Fact]
        public void BsonSerializerRegistry_should_chain_past_null_providers_and_throw_when_none_handles_the_type()
        {
            var registry = new BsonSerializerRegistry();
            registry.RegisterSerializationProvider(new PrimitiveSerializationProvider());
            registry.RegisterSerializationProvider(new NullReturningProvider()); // providers are consulted most recently registered first
            registry.GetSerializer(typeof(int)).Should().BeOfType<Int32Serializer>();

            var empty = new BsonSerializerRegistry();
            empty.RegisterSerializationProvider(new NullReturningProvider());
            Assert.Throws<BsonSerializationException>(() => empty.GetSerializer(typeof(int)));
        }

        // ---- IBsonSerializerRegistry ----

        [Fact]
        public void IBsonSerializerRegistry_GetSerializer_should_return_non_null()
        {
            var type = typeof(IBsonSerializerRegistry);
            var getSerializer = Method(type, "GetSerializer", typeof(Type));
            Return(getSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(GenericMethod(type, "GetSerializer", 0)).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: the registry throws rather than returning null
            IBsonSerializerRegistry registry = CreateDomain().SerializerRegistry;
            registry.GetSerializer(typeof(int)).Should().NotBeNull();
            registry.GetSerializer<string>().Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => registry.GetSerializer(null)).ParamName.Should().Be("type");
            Assert.Throws<BsonSerializationException>(() => new BsonSerializerRegistry().GetSerializer(typeof(int)));
        }

        // ---- IBsonSerializationDomain (internal) ----

        [Fact]
        public void IBsonSerializationDomain_properties_should_be_non_null()
        {
            var type = typeof(IBsonSerializationDomain);
            foreach (var name in new[] { "Name", "SerializerRegistry", "ClassMapRegistry", "ConventionRegistry", "BsonDefaults", "ConfigLock" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            var domain = CreateDomain();
            domain.Name.Should().Be("NullableClassMapContractTests");
            domain.SerializerRegistry.Should().NotBeNull();
            domain.ClassMapRegistry.Should().NotBeNull();
            domain.ConventionRegistry.Should().NotBeNull();
            domain.BsonDefaults.Should().NotBeNull();
            domain.ConfigLock.Should().NotBeNull();
            BsonSerializationDomain.Default.Should().NotBeNull();
        }

        [Fact]
        public void IBsonSerializationDomain_lookups_should_have_the_expected_nullability()
        {
            var type = typeof(IBsonSerializationDomain);

            var lookupActualType = Method(type, "LookupActualType", typeof(Type), typeof(BsonValue));
            Return(lookupActualType).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookupActualType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(lookupActualType, 1).WriteState.Should().Be(NullabilityState.Nullable);

            var lookupDiscriminatorConvention = Method(type, "LookupDiscriminatorConvention", typeof(Type));
            Return(lookupDiscriminatorConvention).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookupDiscriminatorConvention, 0).WriteState.Should().Be(NullabilityState.NotNull);

            var lookupIdGenerator = Method(type, "LookupIdGenerator", typeof(Type));
            Return(lookupIdGenerator).ReadState.Should().Be(NullabilityState.Nullable);
            Param(lookupIdGenerator, 0).WriteState.Should().Be(NullabilityState.NotNull);

            var lookupSerializer = Method(type, "LookupSerializer", typeof(Type));
            Return(lookupSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookupSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(GenericMethod(type, "LookupSerializer", 0)).ReadState.Should().Be(NullabilityState.NotNull);

            var getDiscriminators = Method(type, "GetDiscriminatorsForTypeAndSubTypes", typeof(Type));
            Return(getDiscriminators).ReadState.Should().Be(NullabilityState.NotNull);
            Return(getDiscriminators).ElementType.ReadState.Should().Be(NullabilityState.NotNull);

            var getOrRegister = Method(type, "GetOrRegisterDiscriminatorConvention", typeof(Type), typeof(IDiscriminatorConvention));
            Return(getOrRegister).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getOrRegister, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            var domain = CreateDomain();
            domain.LookupActualType(typeof(C), null).Should().Be(typeof(C)); // a null discriminator means the nominal type
            domain.LookupDiscriminatorConvention(typeof(C)).Should().NotBeNull();
            domain.LookupDiscriminatorConvention(typeof(object)).Should().BeOfType<ObjectDiscriminatorConvention>();
            domain.UseZeroIdChecker.Should().BeFalse();
            domain.LookupIdGenerator(typeof(StructWithoutIEquatable)).Should().BeNull(); // no generator registered and no checker enabled
            var zeroChecked = CreateDomain();
            zeroChecked.UseZeroIdChecker = true;
            zeroChecked.LookupIdGenerator(typeof(StructWithoutIEquatable)).Should().BeNull(); // zero checker enabled but the type is not IEquatable<T>
            domain.LookupSerializer(typeof(C)).Should().NotBeNull();
            domain.LookupSerializer<C>().Should().NotBeNull();
            domain.GetDiscriminatorsForTypeAndSubTypes(typeof(C)).Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => domain.LookupSerializer(null));
        }

        [Fact]
        public void IBsonSerializationDomain_registrations_should_have_the_expected_nullability()
        {
            var type = typeof(IBsonSerializationDomain);
            Param(Method(type, "RegisterDiscriminator", typeof(Type), typeof(BsonValue)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterDiscriminatorConvention", typeof(Type), typeof(IDiscriminatorConvention)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterIdGenerator", typeof(Type), typeof(IIdGenerator)), 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "RegisterSerializationProvider", typeof(IBsonSerializationProvider)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterSerializer", typeof(Type), typeof(IBsonSerializer)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "TryRegisterSerializer", typeof(Type), typeof(IBsonSerializer)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterGenericSerializerDefinition", typeof(Type), typeof(Type)), 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            var domain = CreateDomain();
            domain.UseNullIdChecker = true;
            domain.RegisterIdGenerator(typeof(string), null); // a registered null means "no id generator" and is remembered
            domain.LookupIdGenerator(typeof(string)).Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => domain.RegisterDiscriminator(typeof(C), null));
            Assert.Throws<ArgumentNullException>(() => domain.RegisterSerializationProvider(null));
            Assert.Throws<ArgumentNullException>(() => domain.RegisterSerializer(typeof(C), null));
            Assert.Throws<ArgumentNullException>(() => domain.TryRegisterSerializer(typeof(C), null));
        }

        [Fact]
        public void IBsonSerializationDomain_Serialize_and_Deserialize_should_carry_null()
        {
            var type = typeof(IBsonSerializationDomain);
            var deserialize = Method(type, "Deserialize", typeof(IBsonReader), typeof(Type), typeof(Action<BsonDeserializationContext.Builder>));
            Return(deserialize).ReadState.Should().Be(NullabilityState.Nullable);
            Param(deserialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(deserialize, 2).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var input in new[] { typeof(BsonDocument), typeof(byte[]), typeof(System.IO.Stream), typeof(string), typeof(System.IO.TextReader) })
            {
                var overload = Method(type, "Deserialize", input, typeof(Type), typeof(Action<BsonDeserializationContext.Builder>));
                Return(overload).ReadState.Should().Be(NullabilityState.Nullable, input.Name);
                Param(overload, 0).WriteState.Should().Be(NullabilityState.NotNull, input.Name);
                Param(overload, 2).WriteState.Should().Be(NullabilityState.Nullable, input.Name);
            }

            var genericDeserialize = type.GetMethods().Where(m => m.Name == "Deserialize" && m.IsGenericMethodDefinition).ToList();
            genericDeserialize.Should().HaveCount(6);
            foreach (var overload in genericDeserialize)
            {
                Return(overload).ReadState.Should().NotBe(NullabilityState.Unknown);
                IsAnnotatedNullable(overload.ReturnParameter).Should().BeFalse(); // TNominalType carries its own nullability
                Param(overload, 0).WriteState.Should().Be(NullabilityState.NotNull);
                Param(overload, 1).WriteState.Should().Be(NullabilityState.Nullable);
            }

            var serialize = Method(type, "Serialize", typeof(IBsonWriter), typeof(Type), typeof(object), typeof(Action<BsonSerializationContext.Builder>), typeof(BsonSerializationArgs));
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 2).WriteState.Should().Be(NullabilityState.Nullable);
            Param(serialize, 3).WriteState.Should().Be(NullabilityState.Nullable);

            var genericSerialize = GenericMethod(type, "Serialize", 4);
            Param(genericSerialize, 1).WriteState.Should().NotBe(NullabilityState.Unknown);
            IsAnnotatedNullable(genericSerialize.GetParameters()[1]).Should().BeFalse();
            Param(genericSerialize, 2).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: BSON null <-> null through the untyped overloads
            var domain = CreateDomain();
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("x");
                domain.Serialize(writer, typeof(string), (object)null);
                writer.WriteEndDocument();
            }
            document["x"].Should().Be(BsonNull.Value);

            using (var reader = new BsonDocumentReader(document))
            {
                reader.ReadStartDocument();
                reader.ReadName("x");
                domain.Deserialize(reader, typeof(string)).Should().BeNull();
            }
        }

        // ---- IBsonClassMapRegistry (internal) ----

        [Fact]
        public void IBsonClassMapRegistry_members_should_be_non_null()
        {
            var type = typeof(IBsonClassMapRegistry);
            var getRegistered = Method(type, "GetRegisteredClassMaps");
            Return(getRegistered).ReadState.Should().Be(NullabilityState.NotNull);
            Return(getRegistered).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "IsClassMapRegistered", typeof(Type)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var lookup = Method(type, "LookupClassMap", typeof(Type));
            Return(lookup).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookup, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterClassMap", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(GenericMethod(type, "RegisterClassMap", 0)).ReadState.Should().Be(NullabilityState.NotNull);
            var registerWithInitializer = GenericMethod(type, "RegisterClassMap", 1);
            Return(registerWithInitializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(registerWithInitializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var tryRegister in type.GetMethods().Where(m => m.Name == "TryRegisterClassMap" && m.GetParameters().Length == 1))
            {
                Param(tryRegister, 0).WriteState.Should().Be(NullabilityState.NotNull, tryRegister.ToString());
            }

            // behavior
            var registry = CreateDomain().ClassMapRegistry;
            registry.LookupClassMap(typeof(C)).Should().NotBeNull();
            registry.GetRegisteredClassMaps().Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => registry.LookupClassMap(null)).ParamName.Should().Be("classType");
            Assert.Throws<ArgumentNullException>(() => registry.IsClassMapRegistered(null)).ParamName.Should().Be("type");
            Assert.Throws<ArgumentNullException>(() => registry.RegisterClassMap((BsonClassMap)null)).ParamName.Should().Be("classMap");
            Assert.Throws<ArgumentNullException>(() => registry.TryRegisterClassMap((Func<BsonClassMap<C>>)null)).ParamName.Should().Be("classMapFactory");
        }

        // ---- ICreatorSelector (internal) ----

        [Fact]
        public void ICreatorSelector_SelectCreator_should_return_nullable_and_take_nullable_values()
        {
            var selectCreator = Method(typeof(ICreatorSelector), "SelectCreator", typeof(BsonClassMap), typeof(Dictionary<string, object>));
            Return(selectCreator).ReadState.Should().Be(NullabilityState.Nullable);
            Param(selectCreator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(selectCreator, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(selectCreator, 1).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.NotNull);
            Param(selectCreator, 1).GenericTypeArguments[1].WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: null when no creator matches; deserialized values can be null
            var classMap = CreateDomain().ClassMapRegistry.LookupClassMap(typeof(ClassWithCreator));
            ICreatorSelector selector = new MostArgumentsCreatorSelector();
            selector.SelectCreator(classMap, new Dictionary<string, object>()).Should().BeNull();
            selector.SelectCreator(classMap, new Dictionary<string, object> { { "X", 1 } }).Should().NotBeNull();
            selector.SelectCreator(classMap, new Dictionary<string, object> { { "X", null } }).Should().NotBeNull();
        }

        // ---- Conventions ----

        [Fact]
        public void Convention_interfaces_should_be_non_null()
        {
            Property(typeof(IConvention), "Name").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IClassMapConvention), "Apply", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IMemberMapConvention), "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(ICreatorMapConvention), "Apply", typeof(BsonCreatorMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IPostProcessingConvention), "PostProcess", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var conventions = Property(typeof(IConventionPack), "Conventions");
            conventions.ReadState.Should().Be(NullabilityState.NotNull);
            conventions.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: names are guarded, and the runner passes non-null maps to every kind of convention
            Assert.Throws<ArgumentNullException>(() => new DelegateClassMapConvention(null, cm => { })).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => new ConventionPack().Add(null)).ParamName.Should().Be("convention");
            var recording = new RecordingConvention();
            recording.Name.Should().Be("Recording");
            var classMap = new BsonClassMap<ClassWithCreator>();
            classMap.MapProperty(c => c.X);
            classMap.MapCreator(c => new ClassWithCreator(c.X));
            new ConventionRunner(new ConventionPack { recording }).Apply(classMap);
            recording.Received.Should().HaveCount(4);
            recording.Received.Should().NotContainNulls();
            DefaultConventionPack.Instance.Conventions.Should().NotContainNulls();
            AttributeConventionPack.Instance.Conventions.Should().NotContainNulls();
        }

        [Fact]
        public void IConventionRegistry_members_should_be_non_null()
        {
            var type = typeof(IConventionRegistry);
            var lookup = Method(type, "Lookup", typeof(Type));
            Return(lookup).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookup, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var register = Method(type, "Register", typeof(string), typeof(IConventionPack), typeof(Func<Type, bool>));
            Param(register, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(register, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(register, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Remove", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            var registry = CreateDomain().ConventionRegistry;
            registry.Lookup(typeof(C)).Conventions.Should().NotBeEmpty();
            Assert.Throws<ArgumentNullException>(() => registry.Lookup(null)).ParamName.Should().Be("type");
            Assert.Throws<ArgumentNullException>(() => registry.Register(null, new ConventionPack(), t => true)).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => registry.Register("x", null, t => true)).ParamName.Should().Be("conventions");
            Assert.Throws<ArgumentNullException>(() => registry.Register("x", new ConventionPack(), null)).ParamName.Should().Be("filter");
            Assert.Throws<ArgumentNullException>(() => registry.Remove(null)).ParamName.Should().Be("name");
        }

        [Fact]
        public void IDiscriminatorConvention_GetDiscriminator_should_return_nullable()
        {
            var type = typeof(IDiscriminatorConvention);
            Property(type, "ElementName").ReadState.Should().Be(NullabilityState.NotNull);
            var getActualType = Method(type, "GetActualType", typeof(IBsonReader), typeof(Type));
            Return(getActualType).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getActualType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getActualType, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var getDiscriminator = Method(type, "GetDiscriminator", typeof(Type), typeof(Type));
            Return(getDiscriminator).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getDiscriminator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getDiscriminator, 1).WriteState.Should().Be(NullabilityState.NotNull);

            var getDiscriminators = Method(typeof(IScalarDiscriminatorConvention), "GetDiscriminatorsForTypeAndSubTypes", typeof(Type));
            Return(getDiscriminators).ReadState.Should().Be(NullabilityState.NotNull);
            Return(getDiscriminators).ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Param(getDiscriminators, 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: the standard conventions return null when no discriminator is needed; ElementName is guarded
            var domain = CreateDomain();
            IDiscriminatorConvention scalar = new ScalarDiscriminatorConvention(domain, "_t");
            IDiscriminatorConvention hierarchical = new HierarchicalDiscriminatorConvention(domain, "_t");
            IDiscriminatorConvention objectConvention = new ObjectDiscriminatorConvention(domain, "_t");
            scalar.GetDiscriminator(typeof(C), typeof(C)).Should().BeNull();
            hierarchical.GetDiscriminator(typeof(C), typeof(C)).Should().BeNull();
            scalar.GetDiscriminator(typeof(object), typeof(C)).Should().Be((BsonValue)"C");
            objectConvention.GetDiscriminator(typeof(object), typeof(C)).Should().NotBeNull();
            ((IScalarDiscriminatorConvention)scalar).GetDiscriminatorsForTypeAndSubTypes(typeof(C)).Should().NotBeNull();
            scalar.ElementName.Should().Be("_t");
            Assert.Throws<ArgumentException>(() => new ScalarDiscriminatorConvention(null)).ParamName.Should().Be("elementName");
            Assert.Throws<ArgumentNullException>(() => new ObjectDiscriminatorConvention(null)).ParamName.Should().Be("elementName");

            using var reader = new BsonDocumentReader(new BsonDocument("x", 1));
            reader.ReadStartDocument();
            reader.ReadName("x");
            objectConvention.GetActualType(reader, typeof(object)).Should().Be(typeof(int));
        }

        // ---- Attribute interfaces ----

        [Fact]
        public void Attribute_interfaces_should_take_non_null_maps()
        {
            Param(Method(typeof(IBsonClassMapAttribute), "Apply", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IBsonMemberMapAttribute), "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IBsonCreatorMapAttribute), "Apply", typeof(BsonCreatorMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IBsonPostProcessingAttribute), "PostProcess", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: attributes act on the map they are given
            var classMap = new BsonClassMap<C>();
            var memberMap = classMap.MapProperty(c => c.Name);
            ((IBsonClassMapAttribute)new BsonIgnoreExtraElementsAttribute()).Apply(classMap);
            classMap.IgnoreExtraElements.Should().BeTrue();
            ((IBsonMemberMapAttribute)new BsonElementAttribute("n")).Apply(memberMap);
            memberMap.ElementName.Should().Be("n");
            Assert.Throws<NullReferenceException>(() => ((IBsonClassMapAttribute)new BsonIgnoreExtraElementsAttribute()).Apply(null)); // unguarded, unchanged
        }

        // ---- Class maps, member maps, creator maps (Task 2) ----

        private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

        private static NullabilityInfo NonPublicProperty(Type type, string name)
        {
            var property = type.GetProperty(name, NonPublicInstance);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(property);
        }

        private static MethodInfo NonPublicMethod(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, NonPublicInstance, null, parameterTypes, null);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        public class MapTarget
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public int? Count { get; set; }
            public Dictionary<string, object> Extra { get; set; }
            public BsonDocument ExtraDocument { get; set; }
            public Dictionary<string, int> NotExtra { get; set; }
        }

        public class ClassWithArray
        {
            public ClassWithArray(int[] values)
            {
                Values = values;
            }

            public int X { get; set; }
            public int[] Values { get; }
        }

        public class Backed : BsonDocumentBackedClass
        {
            public Backed(BsonDocument backingDocument, IBsonDocumentSerializer serializer)
                : base(backingDocument, serializer)
            {
            }

            public string GetName() => GetValue<string>("Name");
            public string GetNameOr(string defaultValue) => GetValue("Name", defaultValue);
            public void SetName(string value) => SetValue("Name", value);
        }

        private sealed class BackedSerializer : BsonDocumentBackedClassSerializer<Backed>
        {
            public BackedSerializer()
            {
                RegisterMember("Name", "name", StringSerializer.Instance);
            }

            protected override Backed CreateInstance(BsonDocument backingDocument) => new Backed(backingDocument, this);
        }

        // a third-party document serializer whose member infos have no element name
        private sealed class NamelessMemberSerializer : SerializerBase<Backed>, IBsonDocumentSerializer
        {
            public bool TryGetMemberSerializationInfo(string memberName, out BsonSerializationInfo serializationInfo)
            {
                serializationInfo = new BsonSerializationInfo(null, StringSerializer.Instance, typeof(string));
                return true;
            }
        }

        private sealed class VisitingCompiler : CreatorMapDelegateCompiler
        {
            public Expression VisitExpression(Expression node) => Visit(node);
        }

        [Fact]
        public void BsonClassMap_properties_should_have_the_expected_nullability()
        {
            var type = typeof(BsonClassMap);
            foreach (var name in new[] { "BaseClassMap", "IdMemberMap", "ExtraElementsMemberMap" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
            foreach (var name in new[] { "AllMemberMaps", "ClassType", "CreatorMaps", "ConventionPack", "DeclaredMemberMaps", "Discriminator", "KnownTypes" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Property(type, "CreatorMaps").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "DeclaredMemberMaps").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            NonPublicProperty(type, "ElementTrie").ReadState.Should().Be(NullabilityState.NotNull);
            Return(NonPublicMethod(type, "GetDiscriminatorConvention")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(type.GetConstructor(new[] { typeof(Type), typeof(BsonClassMap) }), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(type.GetConstructor(new[] { typeof(Type), typeof(BsonClassMap) }), 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonClassMap<MapTarget>).GetConstructor(new[] { typeof(BsonClassMap) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: null before freezing and for "none"; a null base class map means "look it up when freezing"
            var domain = CreateDomain();
            var classMap = new BsonClassMap<MapTarget>(domain);
            classMap.BaseClassMap.Should().BeNull();
            classMap.IdMemberMap.Should().BeNull();
            classMap.ExtraElementsMemberMap.Should().BeNull();
            classMap.Discriminator.Should().Be("MapTarget");
            classMap.Equals(null).Should().BeFalse();
            classMap.Freeze();
            classMap.BaseClassMap.Should().BeSameAs(domain.ClassMapRegistry.LookupClassMap(typeof(object)));
            classMap.IdMemberMap.Should().BeNull();
            classMap.ExtraElementsMemberMap.Should().BeNull();
            classMap.GetDiscriminatorConvention().Should().NotBeNull();
            domain.ClassMapRegistry.LookupClassMap(typeof(object)).BaseClassMap.Should().BeNull(); // null for class object

            var withNullBase = new BsonClassMap(domain, typeof(MapTarget), null);
            withNullBase.BaseClassMap.Should().BeNull();
            withNullBase.Freeze().BaseClassMap.Should().NotBeNull();
        }

        [Fact]
        public void BsonClassMap_member_lookups_should_return_nullable()
        {
            var type = typeof(BsonClassMap);
            var getMemberMap = Method(type, "GetMemberMap", typeof(string));
            Return(getMemberMap).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getMemberMap, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var getMemberMapForElement = Method(type, "GetMemberMapForElement", typeof(string));
            Return(getMemberMapForElement).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getMemberMapForElement, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var genericGetMemberMap = GenericMethod(typeof(BsonClassMap<MapTarget>), "GetMemberMap", 1);
            Return(genericGetMemberMap).ReadState.Should().Be(NullabilityState.Nullable);
            Param(genericGetMemberMap, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(GenericMethod(typeof(BsonClassMap<MapTarget>), "MapMember", 1)).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            var classMap = new BsonClassMap<MapTarget>(CreateDomain());
            classMap.MapProperty(c => c.Name);
            classMap.GetMemberMap("Name").Should().NotBeNull();
            classMap.GetMemberMap("Missing").Should().BeNull();
            classMap.GetMemberMap(c => c.Id).Should().BeNull(); // not mapped
            Assert.Throws<ArgumentNullException>(() => classMap.GetMemberMap((string)null)).ParamName.Should().Be("memberName");
            classMap.Freeze();
            classMap.GetMemberMapForElement("Name").Should().NotBeNull();
            classMap.GetMemberMapForElement("missing").Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => classMap.GetMemberMapForElement(null)).ParamName.Should().Be("elementName");
        }

        [Fact]
        public void BsonClassMap_CreateInstance_and_SetCreator_should_carry_null()
        {
            var type = typeof(BsonClassMap);
            Return(Method(type, "CreateInstance")).ReadState.Should().Be(NullabilityState.Nullable);
            var setCreator = Method(type, "SetCreator", typeof(Func<object>));
            Param(setCreator, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(setCreator, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable);
            Return(setCreator).ReadState.Should().Be(NullabilityState.NotNull);
            var typedCreateInstance = typeof(BsonClassMap<MapTarget>).GetMethod("CreateInstance", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Return(typedCreateInstance).ReadState.Should().Be(NullabilityState.Nullable);

            // behavior: a creator may return null (the class map serializer checks for it); a null creator means the default creator
            var classMap = new BsonClassMap<MapTarget>(CreateDomain());
            classMap.SetCreator(() => null);
            classMap.SetCreator(null).Should().BeSameAs(classMap);
            classMap.Freeze();
            classMap.CreateInstance().Should().BeOfType<MapTarget>();

            var nullCreating = new BsonClassMap<MapTarget>(CreateDomain());
            nullCreating.SetCreator(() => null);
            nullCreating.Freeze();
            nullCreating.CreateInstance().Should().BeNull();
            ((BsonClassMap)nullCreating).CreateInstance().Should().BeNull();
            Assert.Throws<InvalidOperationException>(() => new BsonClassMap<MapTarget>(CreateDomain()).CreateInstance()); // not frozen
        }

        [Fact]
        public void BsonClassMap_setters_should_have_the_expected_nullability()
        {
            var type = typeof(BsonClassMap);
            Param(Method(type, "SetIdMember", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "SetExtraElementsMember", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "SetDiscriminator", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "SetDiscriminatorConvention", typeof(IDiscriminatorConvention)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "AddKnownType", typeof(Type)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "MapMember", typeof(MemberInfo)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "MapCreator", typeof(Delegate), typeof(string[])), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "MapCreator", typeof(Delegate), typeof(string[])), 1).ElementType.WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: SetIdMember(null) means "no id member"; the others are guarded
            var classMap = new BsonClassMap<MapTarget>(CreateDomain());
            var idMap = classMap.MapIdProperty(c => c.Id);
            classMap.IdMemberMap.Should().BeSameAs(idMap);
            classMap.SetIdMember(null);
            classMap.IdMemberMap.Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => classMap.SetExtraElementsMember(null)).ParamName.Should().Be("memberMap");
            Assert.Throws<ArgumentNullException>(() => classMap.SetDiscriminator(null)).ParamName.Should().Be("discriminator");
            Assert.Throws<ArgumentNullException>(() => classMap.SetDiscriminatorConvention(null)).ParamName.Should().Be("discriminatorConvention");
            Assert.Throws<ArgumentNullException>(() => classMap.MapMember((MemberInfo)null)).ParamName.Should().Be("memberInfo");
            Assert.Throws<NullReferenceException>(() => classMap.AddKnownType(null)); // unguarded, unchanged
            Assert.Throws<ArgumentNullException>(() => classMap.MapCreator((Delegate)(Func<int, MapTarget>)(x => new MapTarget()), (string[])null)).ParamName.Should().Be("argumentNames");
        }

        [Fact]
        public void BsonClassMap_SetExtraElementsMember_should_accept_only_BsonDocument_or_IDictionary_string_object()
        {
            // the 1c BsonClassMapSerializer invariant: Activator.CreateInstance(extraElementsMemberMap.MemberType) is never asked for a Nullable<T>
            var classMap = new BsonClassMap<MapTarget>(CreateDomain());
            Assert.Throws<InvalidOperationException>(() => classMap.MapExtraElementsMember(c => c.Count));
            Assert.Throws<InvalidOperationException>(() => classMap.MapExtraElementsMember(c => c.Name));
            Assert.Throws<InvalidOperationException>(() => classMap.MapExtraElementsMember(c => c.NotExtra));
            classMap.ExtraElementsMemberMap.Should().BeNull();
            classMap.MapExtraElementsMember(c => c.ExtraDocument).MemberType.Should().Be(typeof(BsonDocument));
            classMap.MapExtraElementsMember(c => c.Extra).MemberType.Should().Be(typeof(Dictionary<string, object>));
            classMap.ExtraElementsMemberMap.MemberName.Should().Be("Extra");
            classMap.UnmapMember(c => c.Extra);
            classMap.ExtraElementsMemberMap.Should().BeNull();
        }

        [Fact]
        public void BsonClassMap_Freeze_should_reject_duplicate_element_names_and_be_idempotent()
        {
            // the 1c BsonClassMapSerializer invariant: no other member uses the extra elements member's element name
            var duplicate = new BsonClassMap<MapTarget>(CreateDomain());
            duplicate.MapExtraElementsMember(c => c.Extra);
            duplicate.MapProperty(c => c.Name).SetElementName("Extra");
            Assert.Throws<BsonSerializationException>(() => duplicate.Freeze());

            Return(Method(typeof(BsonClassMap), "Freeze")).ReadState.Should().Be(NullabilityState.NotNull);
            var classMap = new BsonClassMap<MapTarget>(CreateDomain());
            classMap.MapExtraElementsMember(c => c.Extra);
            classMap.MapProperty(c => c.Name);
            classMap.Freeze().Should().BeSameAs(classMap);
            classMap.Freeze().Should().BeSameAs(classMap);
            classMap.ExtraElementsMemberMap.Should().NotBeNull();
            classMap.ExtraElementsMemberMapIndex.Should().BeGreaterOrEqualTo(0);
            classMap.AllMemberMaps[classMap.ExtraElementsMemberMapIndex].Should().BeSameAs(classMap.ExtraElementsMemberMap);
            Assert.Throws<InvalidOperationException>(() => classMap.SetIdMember(null));
        }

        [Fact]
        public void BsonClassMap_static_helpers_should_be_non_null()
        {
            var type = typeof(BsonClassMap);
            Param(Method(type, "IsClassMapRegistered", typeof(Type)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var lookup = Method(type, "LookupClassMap", typeof(Type));
            Return(lookup).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookup, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterClassMap", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(GenericMethod(type, "RegisterClassMap", 1), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "GetMemberInfoType", typeof(MemberInfo))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: guarded (these throw before touching the default registry)
            Assert.Throws<ArgumentNullException>(() => BsonClassMap.IsClassMapRegistered(null));
            Assert.Throws<ArgumentNullException>(() => BsonClassMap.LookupClassMap(null));
            Assert.Throws<ArgumentNullException>(() => BsonClassMap.RegisterClassMap((BsonClassMap)null));
            Assert.Throws<ArgumentNullException>(() => BsonClassMap.GetMemberInfoType(null)).ParamName.Should().Be("memberInfo");
        }

        [Fact]
        public void BsonMemberMap_properties_should_have_the_expected_nullability()
        {
            var type = typeof(BsonMemberMap);
            foreach (var name in new[] { "IdGenerator", "ShouldSerializeMethod", "DefaultValue" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
            foreach (var name in new[] { "ClassMap", "MemberName", "MemberType", "ElementName", "MemberInfo", "Getter", "Setter" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Property(type, "Getter").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Getter").GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, "Setter").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "Setter").GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, "GetSerializer")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var constructor = type.GetConstructor(new[] { typeof(BsonClassMap), typeof(MemberInfo) });
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior
            var classMap = new BsonClassMap<MapTarget>(CreateDomain());
            var nameMap = classMap.MapProperty(c => c.Name);
            nameMap.IdGenerator.Should().BeNull();
            nameMap.ShouldSerializeMethod.Should().BeNull();
            nameMap.DefaultValue.Should().BeNull(); // the default of a reference type
            nameMap.ElementName.Should().Be("Name");
            var target = new MapTarget();
            nameMap.Getter(target).Should().BeNull();
            nameMap.Setter(target, "x");
            nameMap.Setter(target, null);
            target.Name.Should().BeNull();
            nameMap.GetSerializer().Should().NotBeNull();
            nameMap.Equals(null).Should().BeFalse();
            Assert.Throws<NullReferenceException>(() => new BsonMemberMap(null, typeof(MapTarget).GetProperty("Name")));
            Assert.Throws<ArgumentNullException>(() => new BsonMemberMap(classMap, null)).ParamName.Should().Be("memberInfo");
        }

        [Fact]
        public void BsonMemberMap_setters_should_have_the_expected_nullability()
        {
            var type = typeof(BsonMemberMap);
            Param(Method(type, "SetDefaultValue", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var setDefaultValueCreator = Method(type, "SetDefaultValue", typeof(Func<object>));
            Param(setDefaultValueCreator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(setDefaultValueCreator, 0).GenericTypeArguments[0].WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "SetIdGenerator", typeof(IIdGenerator)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "SetShouldSerializeMethod", typeof(Func<object, bool>)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "SetSerializer", typeof(IBsonSerializer)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "SetElementName", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var shouldSerialize = Method(type, "ShouldSerialize", typeof(object), typeof(object));
            Param(shouldSerialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(shouldSerialize, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "ApplyDefaultValue", typeof(object)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "Reset")).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior
            var classMap = new BsonClassMap<MapTarget>(CreateDomain());
            var nameMap = classMap.MapProperty(c => c.Name);
            Assert.Throws<ArgumentNullException>(() => nameMap.SetDefaultValue(null)).ParamName.Should().Be("defaultValueCreator"); // a null literal binds to the Func<object> overload
            nameMap.SetDefaultValue((object)null);
            nameMap.IsDefaultValueSpecified.Should().BeTrue();
            nameMap.DefaultValue.Should().BeNull();
            nameMap.SetDefaultValue(() => null);
            nameMap.DefaultValue.Should().BeNull();
            var target = new MapTarget { Name = "x" };
            nameMap.ApplyDefaultValue(target);
            target.Name.Should().BeNull();
            nameMap.SetIdGenerator(null).IdGenerator.Should().BeNull();
            nameMap.SetShouldSerializeMethod(o => false);
            nameMap.ShouldSerialize(target, "x").Should().BeFalse();
            nameMap.SetShouldSerializeMethod(null).ShouldSerializeMethod.Should().BeNull();
            nameMap.ShouldSerialize(target, null).Should().BeTrue();
            nameMap.SetIgnoreIfNull(true);
            nameMap.ShouldSerialize(target, null).Should().BeFalse();
            Assert.Throws<ArgumentNullException>(() => nameMap.SetSerializer(null)).ParamName.Should().Be("serializer");
            Assert.Throws<ArgumentNullException>(() => nameMap.SetElementName(null)).ParamName.Should().Be("elementName");
        }

        [Fact]
        public void BsonCreatorMap_should_have_the_expected_nullability()
        {
            var type = typeof(BsonCreatorMap);
            var constructor = type.GetConstructor(new[] { typeof(BsonClassMap), typeof(MemberInfo), typeof(Delegate) });
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(constructor, 2).WriteState.Should().Be(NullabilityState.NotNull);
            Property(type, "MemberInfo").ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, "Arguments").ReadState.Should().Be(NullabilityState.Nullable);
            Property(type, "Arguments").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "ClassMap", "Delegate", "ElementNames" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Param(Method(type, "SetArguments", typeof(IEnumerable<MemberInfo>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "SetArguments", typeof(IEnumerable<string>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "HasDefaultValue", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var createInstance = NonPublicMethod(type, "CreateInstance", typeof(Dictionary<string, object>));
            Return(createInstance).ReadState.Should().Be(NullabilityState.Nullable);
            Param(createInstance, 0).GenericTypeArguments[1].WriteState.Should().Be(NullabilityState.Nullable);

            // behavior
            var classMap = new BsonClassMap<ClassWithCreator>(CreateDomain());
            classMap.MapProperty(c => c.X);
            var creatorMap = classMap.MapCreator((Func<int, ClassWithCreator>)(x => x < 0 ? null : new ClassWithCreator(x)));
            creatorMap.MemberInfo.Should().BeNull();
            creatorMap.Arguments.Should().BeNull();
            Assert.Throws<InvalidOperationException>(() => creatorMap.ElementNames); // not frozen
            Assert.Throws<ArgumentNullException>(() => creatorMap.SetArguments((IEnumerable<string>)null)).ParamName.Should().Be("argumentNames");
            Assert.Throws<ArgumentNullException>(() => new BsonCreatorMap(classMap, null, null)).ParamName.Should().Be("delegate");
            creatorMap.SetArguments(new[] { "X" });
            creatorMap.Arguments.Should().ContainSingle();
            creatorMap.Equals(null).Should().BeFalse();
            classMap.Freeze();
            creatorMap.ElementNames.Should().Equal("X");
            creatorMap.HasDefaultValue("X").Should().BeFalse();
            creatorMap.CreateInstance(new Dictionary<string, object> { { "X", -1 } }).Should().BeNull(); // a creator delegate may return null
            creatorMap.CreateInstance(new Dictionary<string, object> { { "X", 1 } }).Should().BeOfType<ClassWithCreator>();
        }

        [Fact]
        public void MostArgumentsCreatorSelector_should_match_ICreatorSelector()
        {
            var selectCreator = Method(typeof(MostArgumentsCreatorSelector), "SelectCreator", typeof(BsonClassMap), typeof(Dictionary<string, object>));
            Return(selectCreator).ReadState.Should().Be(NullabilityState.Nullable);
            Param(selectCreator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(selectCreator, 1).GenericTypeArguments[1].WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: the creator with the most matching arguments wins; null when none matches
            var classMap = new BsonClassMap<ClassWithCreator>(CreateDomain());
            classMap.MapProperty(c => c.X).SetDefaultValue(7);
            var noArguments = classMap.MapCreator((Func<ClassWithCreator>)(() => new ClassWithCreator(0)));
            var oneArgument = classMap.MapCreator(c => new ClassWithCreator(c.X));
            classMap.Freeze();
            var selector = new MostArgumentsCreatorSelector();
            selector.SelectCreator(classMap, new Dictionary<string, object> { { "X", null } }).Should().BeSameAs(oneArgument);
            selector.SelectCreator(classMap, new Dictionary<string, object>()).Should().BeSameAs(oneArgument); // a default value counts
            noArguments.ElementNames.Should().BeEmpty();
            selector.SelectCreator(new BsonClassMap<MapTarget>(CreateDomain()).Freeze(), new Dictionary<string, object>()).Should().BeNull();
        }

        [Fact]
        public void CreatorMapDelegateCompiler_and_ExpressionVisitor_should_have_the_expected_nullability()
        {
            var visit = NonPublicMethod(typeof(MongoDB.Bson.Serialization.ExpressionVisitor), "Visit", typeof(Expression));
            Param(visit, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(visit).ReadState.Should().Be(NullabilityState.Nullable);
            visit.ReturnParameter.CustomAttributes.Should().Contain(a => a.AttributeType.Name == "NotNullIfNotNullAttribute");
            Return(NonPublicMethod(typeof(MongoDB.Bson.Serialization.ExpressionVisitor), "VisitNew", typeof(NewExpression))).ReadState.Should().Be(NullabilityState.NotNull);
            var type = typeof(CreatorMapDelegateCompiler);
            var compileConstructor = Method(type, "CompileConstructorDelegate", typeof(ConstructorInfo));
            Return(compileConstructor).ReadState.Should().Be(NullabilityState.NotNull);
            Param(compileConstructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "CompileFactoryMethodDelegate", typeof(MethodInfo))).ReadState.Should().Be(NullabilityState.NotNull);
            var compileCreator = GenericMethod(type, "CompileCreatorDelegate", 2);
            Return(compileCreator).ReadState.Should().Be(NullabilityState.NotNull);
            Param(compileCreator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(compileCreator, 1).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: Visit(null) returns null; prototype members become parameters, also inside rewritten new and new[] nodes
            var compiler = new VisitingCompiler();
            compiler.VisitExpression(null).Should().BeNull();
            var constant = Expression.Constant(1);
            compiler.VisitExpression(constant).Should().BeSameAs(constant);
            var @delegate = new CreatorMapDelegateCompiler().CompileCreatorDelegate<ClassWithArray>(c => new ClassWithArray(new[] { c.X, 2 }), out var arguments);
            arguments.Select(a => a.Name).Should().Equal("X");
            ((ClassWithArray)@delegate.DynamicInvoke(1)).Values.Should().Equal(1, 2);
            Assert.Throws<BsonSerializationException>(() => new CreatorMapDelegateCompiler().CompileCreatorDelegate<ClassWithCreator>(c => c, out _));
        }

        [Fact]
        public void BsonDocumentBackedClass_should_have_the_expected_nullability()
        {
            var type = typeof(BsonDocumentBackedClass);
            NonPublicProperty(type, "BackingDocument").ReadState.Should().Be(NullabilityState.NotNull);
            var setValue = NonPublicMethod(type, "SetValue", typeof(string), typeof(object));
            Param(setValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(setValue, 1).WriteState.Should().Be(NullabilityState.Nullable);
            foreach (var getValue in type.GetMethods(NonPublicInstance).Where(m => m.Name == "GetValue"))
            {
                Return(getValue).ReadState.Should().NotBe(NullabilityState.Unknown);
                IsAnnotatedNullable(getValue.ReturnParameter).Should().BeFalse(); // T carries the caller's nullability
                Param(getValue, 0).WriteState.Should().Be(NullabilityState.NotNull);
            }
            var constructor = type.GetConstructor(NonPublicInstance, null, new[] { typeof(BsonDocument), typeof(IBsonDocumentSerializer) }, null);
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: null <-> BSON null through the member serializer; missing and unknown members throw
            var backed = new Backed(new BsonDocument(), new BackedSerializer());
            Assert.Throws<KeyNotFoundException>(() => backed.GetName());
            backed.GetNameOr("d").Should().Be("d");
            backed.SetName(null);
            backed.BackingDocument["name"].Should().Be(BsonNull.Value);
            backed.GetName().Should().BeNull();
            backed.SetName("x");
            backed.GetNameOr(null).Should().Be("x");
            Assert.Throws<ArgumentNullException>(() => new Backed(null, new BackedSerializer())).ParamName.Should().Be("backingDocument");
            Assert.Throws<ArgumentNullException>(() => new Backed(new BsonDocument(), null)).ParamName.Should().Be("serializer");

            // unchanged: a member info without an element name makes the backing document throw
            var nameless = new Backed(new BsonDocument(), new NamelessMemberSerializer());
            Assert.Throws<ArgumentNullException>(() => nameless.GetName()).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => nameless.SetName("x")).ParamName.Should().Be("name");
        }

        // ---- Domain, registries and providers (Task 3) ----

        private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

        private static readonly Type[] s_providerTypes =
        {
            typeof(BsonSerializationProviderBase),
            typeof(AttributedSerializationProvider),
            typeof(BsonClassMapSerializationProvider),
            typeof(BsonObjectModelSerializationProvider),
            typeof(CollectionsSerializationProvider),
            typeof(DiscriminatedInterfaceSerializationProvider),
            typeof(PrimitiveSerializationProvider),
            typeof(TypeMappingSerializationProvider)
        };

        [BsonSerializer(typeof(AttributedClassSerializer))]
        public class AttributedClass
        {
        }

        public sealed class AttributedClassSerializer : SerializerBase<AttributedClass>
        {
        }

        public sealed class CSerializer : SerializerBase<C>
        {
        }

        public sealed class OtherCSerializer : SerializerBase<C>
        {
        }

        public sealed class SerializerWithoutSuitableConstructor : SerializerBase<C>
        {
            public SerializerWithoutSuitableConstructor(int unused)
            {
            }
        }

        public interface IShape
        {
        }

        public struct EquatableStruct : IEquatable<EquatableStruct>
        {
            public int Value;
            public bool Equals(EquatableStruct other) => Value == other.Value;
        }

        private sealed class ExposingProvider : BsonSerializationProviderBase
        {
            public override IBsonSerializer GetSerializer(Type type, IBsonSerializerRegistry serializerRegistry) => null;
            public IBsonSerializer Create(Type serializerType, IBsonSerializerRegistry registry) => CreateSerializer(serializerType, registry);
            public IBsonSerializer CreateGeneric(Type definition, Type[] typeArguments, IBsonSerializerRegistry registry) => CreateGenericSerializer(definition, typeArguments, registry);
        }

        [Fact]
        public void Serialization_providers_GetSerializer_should_return_nullable()
        {
            foreach (var type in s_providerTypes)
            {
                var getSerializer = Method(type, "GetSerializer", typeof(Type), typeof(IBsonSerializerRegistry));
                Return(getSerializer).ReadState.Should().Be(NullabilityState.Nullable, type.Name);
                Param(getSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(getSerializer, 1).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            var baseType = typeof(BsonSerializationProviderBase);
            var untyped = Method(baseType, "GetSerializer", typeof(Type));
            Return(untyped).ReadState.Should().Be(NullabilityState.Nullable);
            Param(untyped, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var createSerializer = NonPublicMethod(baseType, "CreateSerializer", typeof(Type), typeof(IBsonSerializerRegistry));
            Return(createSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(createSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(createSerializer, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(NonPublicMethod(baseType, "CreateSerializer", typeof(Type))).ReadState.Should().Be(NullabilityState.NotNull);
            var createGeneric = NonPublicMethod(baseType, "CreateGenericSerializer", typeof(Type), typeof(Type[]), typeof(IBsonSerializerRegistry));
            Return(createGeneric).ReadState.Should().Be(NullabilityState.NotNull);
            Param(createGeneric, 1).ElementType.WriteState.Should().Be(NullabilityState.NotNull);
            Return(NonPublicMethod(baseType, "CreateGenericSerializer", typeof(Type), typeof(Type[]))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: the base creates a serializer or throws; the untyped GetSerializer passes on the abstract overload's null
            var registry = CreateDomain().SerializerRegistry;
            var exposing = new ExposingProvider();
            exposing.GetSerializer(typeof(C)).Should().BeNull();
            exposing.Create(typeof(CSerializer), registry).Should().BeOfType<CSerializer>();
            exposing.CreateGeneric(typeof(QueueSerializer<>), new[] { typeof(int) }, registry).Should().BeOfType<QueueSerializer<int>>();
            Assert.Throws<MissingMethodException>(() => exposing.Create(typeof(SerializerWithoutSuitableConstructor), registry));
        }

        [Fact]
        public void Serialization_providers_should_return_a_serializer_for_handled_types()
        {
            var domain = CreateDomain();
            var registry = domain.SerializerRegistry;

            new AttributedSerializationProvider().GetSerializer(typeof(AttributedClass), registry).Should().BeOfType<AttributedClassSerializer>();
            new BsonClassMapSerializationProvider(domain).GetSerializer(typeof(C), registry).Should().BeOfType<BsonClassMapSerializer<C>>();
            new BsonObjectModelSerializationProvider().GetSerializer(typeof(BsonDocument), registry).Should().BeSameAs(BsonDocumentSerializer.Instance);
            new DiscriminatedInterfaceSerializationProvider().GetSerializer(typeof(IShape), registry).Should().BeOfType<DiscriminatedInterfaceSerializer<IShape>>();
            new PrimitiveSerializationProvider().GetSerializer(typeof(DateTimeKind), registry).Should().BeOfType<EnumSerializer<DateTimeKind>>();
            new PrimitiveSerializationProvider().GetSerializer(typeof(int?), registry).Should().BeOfType<NullableSerializer<int>>();

            var collections = new CollectionsSerializationProvider();
            collections.GetSerializer(typeof(C), registry).Should().BeNull();
            collections.GetSerializer(typeof(List<int>), registry).Should().NotBeNull();
            collections.GetSerializer(typeof(Queue<int>), registry).Should().BeOfType<QueueSerializer<int>>();
            collections.GetSerializer(typeof(int[]), registry).Should().BeOfType<ArraySerializer<int>>();
            collections.GetSerializer(typeof(int[,]), registry).Should().BeOfType<TwoDimensionalArraySerializer<int>>();
            collections.GetSerializer(typeof(System.Collections.ObjectModel.ReadOnlyDictionary<string, int>), registry).Should().NotBeNull();
            collections.GetSerializer(typeof(IReadOnlyDictionary<string, int>), registry).Should().NotBeNull();
            collections.GetSerializer(typeof(IOrderedEnumerable<int>), registry).Should().NotBeNull();
            collections.GetSerializer(typeof(System.Collections.IEnumerable), registry).Should().NotBeNull();
            Assert.Throws<BsonSerializationException>(() => collections.GetSerializer(typeof(int[,,,]), registry));

            var typeMapping = new TypeMappingSerializationProvider();
            typeMapping.GetSerializer(typeof(C), registry).Should().BeNull();
            typeMapping.RegisterMapping(typeof(C), typeof(CSerializer));
            typeMapping.GetSerializer(typeof(C), registry).Should().BeOfType<CSerializer>();
            typeMapping.GetSerializer(typeof(Queue<int>), registry).Should().BeNull();
            typeMapping.RegisterMapping(typeof(Queue<>), typeof(QueueSerializer<>));
            typeMapping.GetSerializer(typeof(Queue<int>), registry).Should().BeOfType<QueueSerializer<int>>();
            var registerMapping = Method(typeof(TypeMappingSerializationProvider), "RegisterMapping", typeof(Type), typeof(Type));
            Param(registerMapping, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(registerMapping, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<ArgumentNullException>(() => typeMapping.RegisterMapping(null, typeof(CSerializer))).ParamName.Should().Be("type");
            Assert.Throws<ArgumentNullException>(() => typeMapping.RegisterMapping(typeof(C), null)).ParamName.Should().Be("serializerType");
        }

        [Fact]
        public void BsonSerializerRegistry_members_should_be_non_null()
        {
            var type = typeof(BsonSerializerRegistry);
            var getSerializer = Method(type, "GetSerializer", typeof(Type));
            Return(getSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(GenericMethod(type, "GetSerializer", 0)).ReadState.Should().Be(NullabilityState.NotNull);
            var registerSerializer = Method(type, "RegisterSerializer", typeof(Type), typeof(IBsonSerializer));
            Param(registerSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(registerSerializer, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var tryRegisterSerializer = Method(type, "TryRegisterSerializer", typeof(Type), typeof(IBsonSerializer));
            Param(tryRegisterSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(tryRegisterSerializer, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterSerializationProvider", typeof(IBsonSerializationProvider)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: a private registry (no global state touched)
            var registry = new BsonSerializerRegistry();
            Assert.Throws<ArgumentNullException>(() => registry.RegisterSerializer(null, new CSerializer())).ParamName.Should().Be("type");
            Assert.Throws<ArgumentNullException>(() => registry.RegisterSerializer(typeof(C), null)).ParamName.Should().Be("serializer");
            Assert.Throws<ArgumentNullException>(() => registry.TryRegisterSerializer(null, new CSerializer())).ParamName.Should().Be("type");
            Assert.Throws<ArgumentNullException>(() => registry.TryRegisterSerializer(typeof(C), null)).ParamName.Should().Be("serializer");
            Assert.Throws<ArgumentNullException>(() => registry.RegisterSerializationProvider(null)).ParamName.Should().Be("serializationProvider");
            Assert.Throws<ArgumentException>(() => registry.GetSerializer(typeof(List<>)));
            var serializer = new CSerializer();
            registry.TryRegisterSerializer(typeof(C), serializer).Should().BeTrue();
            registry.TryRegisterSerializer(typeof(C), serializer).Should().BeFalse();
            registry.TryRegisterSerializer(typeof(C), new CSerializer()).Should().BeFalse(); // serializers compare by value
            Assert.Throws<BsonSerializationException>(() => registry.TryRegisterSerializer(typeof(C), new OtherCSerializer()));
            registry.GetSerializer(typeof(C)).Should().BeSameAs(serializer);
            registry.GetSerializer<C>().Should().BeSameAs(serializer);
        }

        [Fact]
        public void BsonClassMapRegistry_should_create_and_register_class_maps()
        {
            var type = typeof(BsonClassMapRegistry);
            var lookup = Method(type, "LookupClassMap", typeof(Type));
            Return(lookup).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookup, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "GetRegisteredClassMaps")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(type.GetConstructor(new[] { typeof(IBsonSerializationDomain) }), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: LookupClassMap creates, registers and freezes; TryRegisterClassMap registers once
            var registry = CreateDomain().ClassMapRegistry;
            registry.IsClassMapRegistered(typeof(C)).Should().BeFalse();
            var classMap = registry.LookupClassMap(typeof(C));
            classMap.IsFrozen.Should().BeTrue();
            registry.IsClassMapRegistered(typeof(C)).Should().BeTrue();
            registry.LookupClassMap(typeof(C)).Should().BeSameAs(classMap);
            registry.GetRegisteredClassMaps().Should().Contain(classMap);
            registry.TryRegisterClassMap<MapTarget>().Should().BeTrue();
            registry.TryRegisterClassMap<MapTarget>().Should().BeFalse();
            registry.TryRegisterClassMap<ClassWithCreator>(cm => cm.AutoMap()).Should().BeTrue();
            Assert.Throws<ArgumentNullException>(() => registry.TryRegisterClassMap((BsonClassMap<C>)null)).ParamName.Should().Be("classMap");
            Assert.Throws<ArgumentNullException>(() => registry.TryRegisterClassMap((Action<BsonClassMap<C>>)null)).ParamName.Should().Be("classMapInitializer");
        }

        [Fact]
        public void BsonSerializationDomain_should_have_the_expected_nullability()
        {
            var type = typeof(BsonSerializationDomain);
            var defaultProperty = type.GetProperty("Default", BindingFlags.Public | BindingFlags.Static);
            defaultProperty.Should().NotBeNull();
            s_context.Create(defaultProperty).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var factoryName in new[] { "Create", "CreateWithDefaultConfiguration" })
            {
                var factory = type.GetMethod(factoryName, NonPublicStatic, null, new[] { typeof(string) }, null);
                factory.Should().NotBeNull(factoryName);
                Return(factory).ReadState.Should().Be(NullabilityState.NotNull, factoryName);
                Param(factory, 0).WriteState.Should().Be(NullabilityState.NotNull, factoryName);
            }
            foreach (var name in new[] { "Name", "SerializerRegistry", "ClassMapRegistry", "ConventionRegistry", "BsonDefaults", "ConfigLock" })
            {
                Property(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Return(Method(type, "LookupIdGenerator", typeof(Type))).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "RegisterIdGenerator", typeof(Type), typeof(IIdGenerator)), 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "LookupActualType", typeof(Type), typeof(BsonValue)), 1).WriteState.Should().Be(NullabilityState.Nullable);
            Return(Method(type, "Deserialize", typeof(string), typeof(Type), typeof(Action<BsonDeserializationContext.Builder>))).ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Serialize", typeof(IBsonWriter), typeof(Type), typeof(object), typeof(Action<BsonSerializationContext.Builder>), typeof(BsonSerializationArgs)), 2).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: an unconfigured domain has registries but no providers, so lookups throw rather than return null
            var bare = BsonSerializationDomain.Create("bare");
            bare.Name.Should().Be("bare");
            bare.SerializerRegistry.Should().NotBeNull();
            bare.ClassMapRegistry.Should().NotBeNull();
            bare.ConventionRegistry.Should().NotBeNull();
            bare.BsonDefaults.Should().NotBeNull();
            Assert.Throws<BsonSerializationException>(() => bare.LookupSerializer(typeof(int)));
            Assert.Throws<BsonSerializationException>(() => bare.LookupSerializer<string>());
            bare.LookupIdGenerator(typeof(ObjectId)).Should().BeNull(); // no generators registered and no checker enabled (null is cached)
            bare.LookupIdGenerator(typeof(ObjectId)).Should().BeNull();

            // the default configuration registers id generators; the checkers apply only when enabled
            var domain = CreateDomain();
            domain.LookupIdGenerator(typeof(ObjectId)).Should().BeSameAs(MongoDB.Bson.Serialization.IdGenerators.ObjectIdGenerator.Instance);
            domain.UseZeroIdChecker = true;
            domain.LookupIdGenerator(typeof(EquatableStruct)).Should().BeOfType<MongoDB.Bson.Serialization.IdGenerators.ZeroIdChecker<EquatableStruct>>();
            domain.LookupIdGenerator(typeof(StructWithoutIEquatable)).Should().BeNull(); // value type without IEquatable<T>: no generator
            domain.UseNullIdChecker = true;
            domain.LookupIdGenerator(typeof(C)).Should().BeSameAs(MongoDB.Bson.Serialization.IdGenerators.NullIdChecker.Instance);

            // discriminator lookups: null discriminator means the nominal type; unknown discriminators throw
            domain.LookupActualType(typeof(C), null).Should().Be(typeof(C));
            domain.LookupActualType(typeof(object), "MongoDB.Bson.Tests.Serialization.NullableClassMapContractTests+C, MongoDB.Bson.Tests").Should().Be(typeof(C));
            Assert.Throws<BsonSerializationException>(() => domain.LookupActualType(typeof(C), "NoSuchDiscriminator"));
            domain.LookupDiscriminatorConvention(typeof(IShape)).Should().BeSameAs(domain.LookupDiscriminatorConvention(typeof(object)));
            domain.LookupDiscriminatorConvention(typeof(MapTarget)).Should().BeOfType<ScalarDiscriminatorConvention>();
            domain.IsDiscriminatorConventionRegisteredAtThisLevel(typeof(MapTarget)).Should().BeTrue();
            domain.GetOrRegisterDiscriminatorConvention(typeof(MapTarget), new HierarchicalDiscriminatorConvention(domain, "_t")).Should().BeOfType<ScalarDiscriminatorConvention>();
            // unchanged: a pointer type has no base type, so the parent walk throws
            Assert.Throws<ArgumentNullException>(() => domain.LookupDiscriminatorConvention(typeof(int*)));
        }

        [Fact]
        public void BsonSerializationDomain_generic_Deserialize_and_Serialize_should_round_trip_null()
        {
            var domain = CreateDomain();
            domain.Deserialize<string>("null").Should().BeNull();
            domain.Deserialize("null", typeof(string)).Should().BeNull();
            domain.Deserialize<C>(new BsonDocument("Name", BsonNull.Value)).Name.Should().BeNull();
            domain.Deserialize(new BsonDocument("Name", BsonNull.Value), typeof(C)).Should().BeOfType<C>();

            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("x");
                domain.Serialize<string>(writer, null);
                writer.WriteEndDocument();
            }
            document["x"].Should().Be(BsonNull.Value);
        }

        [Fact]
        public void BsonSerializer_facade_properties_and_lookups_should_have_the_expected_nullability()
        {
            var type = typeof(BsonSerializer);
            s_context.Create(type.GetProperty("SerializerRegistry")).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "DefaultSerializationDomain", "ConfigLock" })
            {
                var property = type.GetProperty(name, NonPublicStatic);
                property.Should().NotBeNull(name);
                s_context.Create(property).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            var lookupSerializer = Method(type, "LookupSerializer", typeof(Type));
            Return(lookupSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookupSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(GenericMethod(type, "LookupSerializer", 0)).ReadState.Should().Be(NullabilityState.NotNull);
            var lookupActualType = Method(type, "LookupActualType", typeof(Type), typeof(BsonValue));
            Return(lookupActualType).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookupActualType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(lookupActualType, 1).WriteState.Should().Be(NullabilityState.Nullable);
            var lookupDiscriminatorConvention = Method(type, "LookupDiscriminatorConvention", typeof(Type));
            Return(lookupDiscriminatorConvention).ReadState.Should().Be(NullabilityState.NotNull);
            Param(lookupDiscriminatorConvention, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var lookupIdGenerator = Method(type, "LookupIdGenerator", typeof(Type));
            Return(lookupIdGenerator).ReadState.Should().Be(NullabilityState.Nullable);
            Param(lookupIdGenerator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "IsTypeDiscriminated", typeof(Type)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var getOrRegister = type.GetMethod("GetOrRegisterDiscriminatorConvention", NonPublicStatic);
            Return(getOrRegister).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getOrRegister, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var getDiscriminators = type.GetMethod("GetDiscriminatorsForTypeAndSubTypes", NonPublicStatic);
            Return(getDiscriminators).ReadState.Should().Be(NullabilityState.NotNull);
            Return(getDiscriminators).ElementType.ReadState.Should().Be(NullabilityState.NotNull);

            // behavior (read-only use of the default domain)
            BsonSerializer.SerializerRegistry.Should().NotBeNull();
            BsonSerializer.DefaultSerializationDomain.Should().BeSameAs(BsonSerializationDomain.Default);
            BsonSerializer.LookupSerializer(typeof(int)).Should().BeOfType<Int32Serializer>();
            BsonSerializer.LookupSerializer<string>().Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => BsonSerializer.LookupSerializer(null));
            Assert.Throws<ArgumentException>(() => BsonSerializer.LookupSerializer(typeof(List<>))); // throws rather than returning null
            BsonSerializer.LookupActualType(typeof(C), null).Should().Be(typeof(C));
            BsonSerializer.LookupDiscriminatorConvention(typeof(object)).Should().NotBeNull();
            BsonSerializer.LookupIdGenerator(typeof(ObjectId)).Should().NotBeNull();
            BsonSerializer.IsTypeDiscriminated(typeof(IShape)).Should().BeTrue();
        }

        [Fact]
        public void BsonSerializer_facade_registrations_should_have_the_expected_nullability()
        {
            var type = typeof(BsonSerializer);
            Param(Method(type, "RegisterDiscriminator", typeof(Type), typeof(BsonValue)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterDiscriminatorConvention", typeof(Type), typeof(IDiscriminatorConvention)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterGenericSerializerDefinition", typeof(Type), typeof(Type)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterIdGenerator", typeof(Type), typeof(IIdGenerator)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterIdGenerator", typeof(Type), typeof(IIdGenerator)), 1).WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "RegisterSerializationProvider", typeof(IBsonSerializationProvider)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "RegisterSerializer", typeof(Type), typeof(IBsonSerializer)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(GenericMethod(type, "RegisterSerializer", 1), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "TryRegisterSerializer", typeof(Type), typeof(IBsonSerializer)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(GenericMethod(type, "TryRegisterSerializer", 1), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: every guard throws before the default domain is changed
            Assert.Throws<ArgumentNullException>(() => BsonSerializer.RegisterDiscriminator(typeof(C), null));
            Assert.Throws<ArgumentNullException>(() => BsonSerializer.RegisterGenericSerializerDefinition(typeof(Queue<>), null)).ParamName.Should().Be("serializerType");
            Assert.Throws<ArgumentNullException>(() => BsonSerializer.RegisterSerializationProvider(null)).ParamName.Should().Be("serializationProvider");
            Assert.Throws<ArgumentNullException>(() => BsonSerializer.RegisterSerializer(typeof(C), null)).ParamName.Should().Be("serializer");
            Assert.Throws<ArgumentNullException>(() => BsonSerializer.TryRegisterSerializer(typeof(C), null)).ParamName.Should().Be("serializer");
            Assert.Throws<ArgumentNullException>(() => BsonSerializer.TryRegisterSerializer<C>(null)).ParamName.Should().Be("serializer");
        }

        [Fact]
        public void BsonSerializer_facade_Serialize_and_Deserialize_should_carry_null()
        {
            var type = typeof(BsonSerializer);
            foreach (var input in new[] { typeof(BsonDocument), typeof(IBsonReader), typeof(byte[]), typeof(System.IO.Stream), typeof(string), typeof(System.IO.TextReader) })
            {
                var overload = Method(type, "Deserialize", input, typeof(Type), typeof(Action<BsonDeserializationContext.Builder>));
                Return(overload).ReadState.Should().Be(NullabilityState.Nullable, input.Name);
                Param(overload, 0).WriteState.Should().Be(NullabilityState.NotNull, input.Name);
                Param(overload, 1).WriteState.Should().Be(NullabilityState.NotNull, input.Name);
                Param(overload, 2).WriteState.Should().Be(NullabilityState.Nullable, input.Name);
            }

            var genericDeserialize = type.GetMethods().Where(m => m.Name == "Deserialize" && m.IsGenericMethodDefinition).ToList();
            genericDeserialize.Should().HaveCount(6);
            foreach (var overload in genericDeserialize)
            {
                Return(overload).ReadState.Should().NotBe(NullabilityState.Unknown);
                IsAnnotatedNullable(overload.ReturnParameter).Should().BeFalse(); // TNominalType carries its own nullability
                Param(overload, 0).WriteState.Should().Be(NullabilityState.NotNull);
                Param(overload, 1).WriteState.Should().Be(NullabilityState.Nullable);
            }

            var serialize = Method(type, "Serialize", typeof(IBsonWriter), typeof(Type), typeof(object), typeof(Action<BsonSerializationContext.Builder>), typeof(BsonSerializationArgs));
            Param(serialize, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(serialize, 2).WriteState.Should().Be(NullabilityState.Nullable);
            Param(serialize, 3).WriteState.Should().Be(NullabilityState.Nullable);
            var genericSerialize = GenericMethod(type, "Serialize", 4);
            Param(genericSerialize, 1).WriteState.Should().NotBe(NullabilityState.Unknown);
            IsAnnotatedNullable(genericSerialize.GetParameters()[1]).Should().BeFalse();
            Param(genericSerialize, 2).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: null <-> BSON null through the facade (read-only use of the default domain)
            BsonSerializer.Deserialize<string>("null").Should().BeNull();
            BsonSerializer.Deserialize("null", typeof(string)).Should().BeNull();
            var document = new BsonDocument();
            using (var writer = new BsonDocumentWriter(document))
            {
                writer.WriteStartDocument();
                writer.WriteName("x");
                BsonSerializer.Serialize(writer, typeof(string), (object)null);
                writer.WriteName("y");
                BsonSerializer.Serialize<string>(writer, null);
                writer.WriteEndDocument();
            }
            document["x"].Should().Be(BsonNull.Value);
            document["y"].Should().Be(BsonNull.Value);
        }

        [Fact]
        public void TypeNameDiscriminator_should_return_null_for_unresolvable_names_and_guard_types()
        {
            var type = typeof(TypeNameDiscriminator);
            var getActualType = Method(type, "GetActualType", typeof(string));
            Return(getActualType).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getActualType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var getDiscriminator = Method(type, "GetDiscriminator", typeof(Type));
            Return(getDiscriminator).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getDiscriminator, 0).WriteState.Should().Be(NullabilityState.NotNull);

            TypeNameDiscriminator.GetActualType("No.Such.Type, NoSuchAssembly").Should().BeNull();
            TypeNameDiscriminator.GetActualType("System.Collections.Generic.List`1[No.Such.Type]").Should().BeNull();
            TypeNameDiscriminator.GetActualType("System.String").Should().Be(typeof(string));
            TypeNameDiscriminator.GetActualType(TypeNameDiscriminator.GetDiscriminator(typeof(List<int>))).Should().Be(typeof(List<int>));
            Assert.Throws<ArgumentNullException>(() => TypeNameDiscriminator.GetDiscriminator(null)).ParamName.Should().Be("type");

            // a generic parameter has no FullName: null in a well-known assembly, ", assembly" otherwise, NullReferenceException when nested in a constructed generic
            var wellKnownParameter = typeof(List<>).GetGenericArguments()[0];
            TypeNameDiscriminator.GetDiscriminator(wellKnownParameter).Should().BeNull();
            TypeNameDiscriminator.GetDiscriminator(wellKnownParameter.MakeArrayType()).Should().BeNull();
            Assert.Throws<NullReferenceException>(() => TypeNameDiscriminator.GetDiscriminator(typeof(List<>).MakeGenericType(wellKnownParameter)));
            var otherParameter = typeof(NullableClassMapContractTests.GenericHolder<>).GetGenericArguments()[0];
            TypeNameDiscriminator.GetDiscriminator(otherParameter).Should().StartWith(", ");
            Assert.Throws<ArgumentNullException>(() => TypeNameDiscriminator.GetActualType(null));
        }

        [Fact]
        public void BinaryVector_helpers_should_have_non_null_inputs_and_results()
        {
            var vector = new BinaryVectorFloat32(new float[] { 1f, 2f });
            var toBinaryData = GenericMethod(typeof(BinaryVectorExtensions), "ToBsonBinaryData", 1);
            Param(toBinaryData, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(toBinaryData).ReadState.Should().Be(NullabilityState.NotNull);

            var toVector = GenericMethod(typeof(BsonBinaryDataExtensions), "ToBinaryVector", 1);
            var toBytes = Method(typeof(BsonBinaryDataExtensions), "ToBinaryVectorAsBytes", typeof(BsonBinaryData));
            var toArray = GenericMethod(typeof(BsonBinaryDataExtensions), "ToBinaryVectorAsArray", 1);
            foreach (var method in new[] { toVector, toBytes, toArray })
            {
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, method.Name);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
            }

            var readBinaryVector = GenericMethod(typeof(BinaryVectorReader), "ReadBinaryVector", 1);
            Return(readBinaryVector).ReadState.Should().Be(NullabilityState.NotNull);
            var writeToBytes = typeof(BinaryVectorWriter).GetMethods().Single(m => m.Name == "WriteToBytes" && m.GetParameters().Length == 1);
            Param(writeToBytes, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(writeToBytes).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: round trip, and null 'this' arguments fail with NullReferenceException (unchanged)
            var binaryData = vector.ToBsonBinaryData();
            binaryData.SubType.Should().Be(BsonBinarySubType.Vector);
            binaryData.ToBinaryVector<float>().Data.ToArray().Should().Equal(1f, 2f);
            binaryData.ToBinaryVectorAsArray<float>().Items.Should().Equal(1f, 2f);
            binaryData.ToBinaryVectorAsBytes().VectorDataType.Should().Be(BinaryVectorDataType.Float32);
            Assert.Throws<NullReferenceException>(() => BinaryVectorExtensions.ToBsonBinaryData<float>(null));
            Assert.Throws<NullReferenceException>(() => BsonBinaryDataExtensions.ToBinaryVector<float>(null));
            Assert.Throws<InvalidOperationException>(() => new BsonBinaryData(new byte[] { 1 }).ToBinaryVectorAsBytes());
        }

        [Fact]
        public void TypeExtensions_and_SerializerConfigurator_should_tell_the_truth()
        {
            foreach (var name in new[] { "IsAnonymousType", "IsNullable", "IsNullableEnum" })
            {
                var method = Method(typeof(MongoDB.Bson.Serialization.TypeExtensions), name, typeof(Type));
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
            }
            typeof(int?).IsNullable().Should().BeTrue();
            typeof(int).IsNullable().Should().BeFalse();
            typeof(DayOfWeek?).IsNullableEnum().Should().BeTrue();
            typeof(int?).IsNullableEnum().Should().BeFalse();
            typeof(DayOfWeek).IsNullableEnum().Should().BeFalse();
            new { A = 1 }.GetType().IsAnonymousType().Should().BeTrue();
            Assert.Throws<NullReferenceException>(() => MongoDB.Bson.Serialization.TypeExtensions.IsNullable(null));

            var reconfigure = typeof(SerializerConfigurator).GetMethod("ReconfigureSerializerRecursively", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            reconfigure.Should().NotBeNull();
            Return(reconfigure).ReadState.Should().Be(NullabilityState.Nullable);
            Param(reconfigure, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(reconfigure, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(reconfigure, 1).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Param(reconfigure, 1).GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable);

            var serializer = new StringSerializer();
            SerializerConfigurator.ReconfigureSerializerRecursively(serializer, _ => null).Should().BeNull();
            var replacement = new StringSerializer(BsonType.Symbol);
            SerializerConfigurator.ReconfigureSerializerRecursively(serializer, _ => replacement).Should().BeSameAs(replacement);
            var array = new ArraySerializer<string>(serializer);
            SerializerConfigurator.ReconfigureSerializerRecursively(array, _ => null).Should().BeNull();
            SerializerConfigurator.ReconfigureSerializerRecursively(array, _ => replacement).Should().BeOfType<ArraySerializer<string>>();
        }

        // ---- Convention infrastructure and discriminator conventions (Task 5) ----

        [BsonDiscriminator(RootClass = true)]
        public class RootAnimal
        {
        }

        public class Cat : RootAnimal
        {
        }

        public class Lion : Cat
        {
        }

        private sealed class NamedConvention : ConventionBase
        {
            public NamedConvention(string name)
                : base(name)
            {
            }
        }

        private static ConstructorInfo Constructor(Type type, BindingFlags bindingFlags, params Type[] parameterTypes)
        {
            var constructor = type.GetConstructor(bindingFlags, null, parameterTypes, null);
            constructor.Should().NotBeNull($"{type.Name} constructor should exist");
            return constructor;
        }

        private static NullabilityInfo StaticProperty(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(property);
        }

        [Fact]
        public void ConventionBase_and_delegate_conventions_should_be_non_null_and_guard_their_inputs()
        {
            Property(typeof(ConventionBase), "Name").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(typeof(ConventionBase), BindingFlags.NonPublic | BindingFlags.Instance, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var delegateConventions = new[]
            {
                (typeof(DelegateClassMapConvention), typeof(Action<BsonClassMap>), "Apply", typeof(BsonClassMap)),
                (typeof(DelegateMemberMapConvention), typeof(Action<BsonMemberMap>), "Apply", typeof(BsonMemberMap)),
                (typeof(DelegatePostProcessingConvention), typeof(Action<BsonClassMap>), "PostProcess", typeof(BsonClassMap))
            };
            foreach (var (type, actionType, methodName, mapType) in delegateConventions)
            {
                var constructor = Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(string), actionType);
                Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(constructor, 1).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(constructor, 1).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(Method(type, methodName, mapType), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            // behavior: the name and the delegate are guarded; the name defaults to the type name minus "Convention"; the delegate receives the map
            Assert.Throws<ArgumentNullException>(() => new NamedConvention(null)).ParamName.Should().Be("name");
            new NamedConvention("custom").Name.Should().Be("custom");
            new ReadWriteMemberFinderConvention().Name.Should().Be("ReadWriteMemberFinder");
            Assert.Throws<ArgumentNullException>(() => new DelegateClassMapConvention("x", null)).ParamName.Should().Be("action");
            Assert.Throws<ArgumentNullException>(() => new DelegateMemberMapConvention(null, mm => { })).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => new DelegateMemberMapConvention("x", null)).ParamName.Should().Be("action");
            Assert.Throws<ArgumentNullException>(() => new DelegatePostProcessingConvention(null, cm => { })).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => new DelegatePostProcessingConvention("x", null)).ParamName.Should().Be("action");

            var classMap = new BsonClassMap<C>();
            var memberMap = classMap.MapProperty(c => c.Name);
            var received = new List<object>();
            new DelegateClassMapConvention("a", received.Add).Apply(classMap);
            new DelegateMemberMapConvention("b", received.Add).Apply(memberMap);
            new DelegatePostProcessingConvention("c", received.Add).PostProcess(classMap);
            received.Should().Equal(classMap, memberMap, classMap);
        }

        [Fact]
        public void ConventionPack_should_be_non_null_and_guard_its_inputs()
        {
            var type = typeof(ConventionPack);
            var conventions = Property(type, "Conventions");
            conventions.ReadState.Should().Be(NullabilityState.NotNull);
            conventions.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            var getEnumerator = Method(type, "GetEnumerator");
            Return(getEnumerator).ReadState.Should().Be(NullabilityState.NotNull);
            Return(getEnumerator).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Add", typeof(IConvention)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "AddRange", typeof(IEnumerable<IConvention>)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "AddRange", typeof(IEnumerable<IConvention>)), 0).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Append", typeof(IConventionPack)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Remove", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "InsertAfter", "InsertBefore" })
            {
                var method = Method(type, name, typeof(string), typeof(IConvention));
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
                Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull, name);
            }
            foreach (var (name, actionType) in new[] { ("AddClassMapConvention", typeof(Action<BsonClassMap>)), ("AddMemberMapConvention", typeof(Action<BsonMemberMap>)), ("AddPostProcessingConvention", typeof(Action<BsonClassMap>)) })
            {
                var method = Method(type, name, typeof(string), actionType);
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
                Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull, name);
            }

            // behavior: every input is guarded (the Add* helpers through the delegate convention constructors); order is kept
            var pack = new ConventionPack();
            Assert.Throws<ArgumentNullException>(() => pack.AddRange(null)).ParamName.Should().Be("conventions");
            Assert.Throws<ArgumentNullException>(() => pack.Append(null)).ParamName.Should().Be("other");
            Assert.Throws<ArgumentNullException>(() => pack.Remove(null)).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => pack.InsertAfter(null, new NamedConvention("x"))).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => pack.InsertBefore("x", null)).ParamName.Should().Be("convention");
            Assert.Throws<ArgumentNullException>(() => pack.AddClassMapConvention(null, cm => { })).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => pack.AddMemberMapConvention("x", null)).ParamName.Should().Be("action");
            Assert.Throws<ArgumentNullException>(() => pack.AddPostProcessingConvention("x", null)).ParamName.Should().Be("action");
            Assert.Throws<ArgumentOutOfRangeException>(() => pack.InsertAfter("missing", new NamedConvention("x"))).ParamName.Should().Be("name");

            pack.Add(new NamedConvention("b"));
            pack.InsertBefore("b", new NamedConvention("a"));
            pack.InsertAfter("b", new NamedConvention("c"));
            pack.AddClassMapConvention("d", cm => { });
            pack.Append(new ConventionPack { new NamedConvention("e") });
            pack.Select(c => c.Name).Should().Equal("a", "b", "c", "d", "e");
            pack.Remove("c");
            pack.Conventions.Select(c => c.Name).Should().Equal("a", "b", "d", "e");
        }

        [Fact]
        public void ConventionRegistry_and_ConventionRunner_should_be_non_null_and_guard_their_inputs()
        {
            foreach (var type in new[] { typeof(ConventionRegistry), typeof(ConventionRegistryInstance) })
            {
                var lookup = Method(type, "Lookup", typeof(Type));
                Return(lookup).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(lookup, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                var register = Method(type, "Register", typeof(string), typeof(IConventionPack), typeof(Func<Type, bool>));
                Param(register, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(register, 1).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(register, 2).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(register, 2).GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(Method(type, "Remove", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }
            Param(Constructor(typeof(ConventionRunner), BindingFlags.Public | BindingFlags.Instance, typeof(IConventionPack)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(ConventionRunner), "Apply", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior (static facade): the guards throw before any global state is touched
            Assert.Throws<ArgumentNullException>(() => ConventionRegistry.Lookup(null)).ParamName.Should().Be("type");
            Assert.Throws<ArgumentNullException>(() => ConventionRegistry.Register(null, new ConventionPack(), t => true)).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => ConventionRegistry.Register("x", null, t => true)).ParamName.Should().Be("conventions");
            Assert.Throws<ArgumentNullException>(() => ConventionRegistry.Register("x", new ConventionPack(), null)).ParamName.Should().Be("filter");
            Assert.Throws<ArgumentNullException>(() => ConventionRegistry.Remove(null)).ParamName.Should().Be("name");
            ConventionRegistry.Lookup(typeof(C)).Conventions.Should().NotBeEmpty().And.NotContainNulls();

            // behavior (private domain): filtered registration, attributes last, removal
            var domain = CreateDomain();
            var registry = domain.ConventionRegistry;
            var custom = new ConventionPack(domain) { new NamedConvention("custom") };
            registry.Register("custom", custom, t => t == typeof(C));
            var names = registry.Lookup(typeof(C)).Conventions.Select(c => c.Name).ToList();
            names.Should().Contain("custom");
            names.Last().Should().Be("Attribute");
            registry.Lookup(typeof(RootAnimal)).Conventions.Select(c => c.Name).Should().NotContain("custom");
            registry.Remove("custom");
            registry.Lookup(typeof(C)).Conventions.Select(c => c.Name).Should().NotContain("custom");
            Assert.Throws<ArgumentException>(() => registry.Register("other", new ConventionPack(), t => true)); // pack from the default domain

            // behavior (runner): class map, member map, creator map, post-processing conventions run in that order; null is not guarded
            Assert.Throws<ArgumentNullException>(() => new ConventionRunner(null)).ParamName.Should().Be("conventions");
            var order = new List<string>();
            var runnerPack = new ConventionPack
            {
                new DelegatePostProcessingConvention("p", cm => order.Add("post")),
                new DelegateMemberMapConvention("m", mm => order.Add("member " + mm.MemberName)),
                new DelegateClassMapConvention("c", cm => order.Add("class"))
            };
            var classMap = new BsonClassMap<C>();
            classMap.MapProperty(c => c.Id);
            var runner = new ConventionRunner(runnerPack);
            runner.Apply(classMap);
            order.Should().Equal("class", "member Id", "post");
            Assert.Throws<NullReferenceException>(() => runner.Apply(null)); // unguarded, unchanged
        }

        [Fact]
        public void DefaultConventionPack_and_AttributeConventionPack_should_be_non_null()
        {
            foreach (var type in new[] { typeof(DefaultConventionPack), typeof(AttributeConventionPack) })
            {
                StaticProperty(type, "Instance").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                var conventions = Property(type, "Conventions");
                conventions.ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                conventions.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            // behavior
            DefaultConventionPack.Instance.Conventions.Select(c => c.Name).Should().StartWith("ReadWriteMemberFinder");
            AttributeConventionPack.Instance.Conventions.Should().ContainSingle().Which.Name.Should().Be("Attribute");

            // the attribute convention tolerates a creator map without a MemberInfo (delegate creator)
            var classMap = new BsonClassMap<ClassWithCreator>();
            classMap.MapProperty(c => c.X);
            var creatorMap = classMap.MapCreator(c => new ClassWithCreator(c.X));
            creatorMap.MemberInfo.Should().BeNull();
            ((ICreatorMapConvention)AttributeConventionPack.Instance.Conventions.Single()).Apply(creatorMap);
        }

        [Fact]
        public void StandardDiscriminatorConventions_should_have_the_expected_nullability()
        {
            var type = typeof(StandardDiscriminatorConvention);
            StaticProperty(type, "Scalar").ReadState.Should().Be(NullabilityState.NotNull);
            StaticProperty(type, "Hierarchical").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "ElementName").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, BindingFlags.NonPublic | BindingFlags.Instance, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var getActualType = Method(type, "GetActualType", typeof(IBsonReader), typeof(Type));
            Return(getActualType).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getActualType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getActualType, 1).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var conventionType in new[] { type, typeof(ScalarDiscriminatorConvention), typeof(HierarchicalDiscriminatorConvention) })
            {
                var getDiscriminator = Method(conventionType, "GetDiscriminator", typeof(Type), typeof(Type));
                Return(getDiscriminator).ReadState.Should().Be(NullabilityState.Nullable, conventionType.Name);
                Param(getDiscriminator, 0).WriteState.Should().Be(NullabilityState.NotNull, conventionType.Name);
                Param(getDiscriminator, 1).WriteState.Should().Be(NullabilityState.NotNull, conventionType.Name);
            }
            foreach (var conventionType in new[] { typeof(ScalarDiscriminatorConvention), typeof(HierarchicalDiscriminatorConvention) })
            {
                Param(Constructor(conventionType, BindingFlags.Public | BindingFlags.Instance, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull, conventionType.Name);
            }
            var getDiscriminators = Method(typeof(ScalarDiscriminatorConvention), "GetDiscriminatorsForTypeAndSubTypes", typeof(Type));
            Return(getDiscriminators).ReadState.Should().Be(NullabilityState.NotNull);
            Return(getDiscriminators).ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Param(getDiscriminators, 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: statics exist; element names are guarded (ArgumentException, including for null)
            StandardDiscriminatorConvention.Scalar.ElementName.Should().Be("_t");
            StandardDiscriminatorConvention.Hierarchical.ElementName.Should().Be("_t");
            StandardDiscriminatorConvention.Scalar.Equals(null).Should().BeFalse();
            Assert.Throws<ArgumentException>(() => new HierarchicalDiscriminatorConvention(null)).ParamName.Should().Be("elementName");
            Assert.Throws<ArgumentException>(() => new ScalarDiscriminatorConvention("")).ParamName.Should().Be("elementName");

            // behavior: GetDiscriminator returns null when no discriminator is needed, a scalar, or (hierarchical below a root class) an array
            var domain = CreateDomain();
            var scalar = new ScalarDiscriminatorConvention(domain, "_t");
            var hierarchical = new HierarchicalDiscriminatorConvention(domain, "_t");
            scalar.GetDiscriminator(typeof(C), typeof(C)).Should().BeNull();
            hierarchical.GetDiscriminator(typeof(C), typeof(C)).Should().BeNull();
            scalar.GetDiscriminator(typeof(RootAnimal), typeof(Lion)).Should().Be((BsonValue)"Lion");
            hierarchical.GetDiscriminator(typeof(RootAnimal), typeof(Lion)).Should().Be(new BsonArray { "RootAnimal", "Cat", "Lion" });
            hierarchical.GetDiscriminator(typeof(RootAnimal), typeof(RootAnimal)).Should().Be((BsonValue)"RootAnimal"); // the root class itself
            scalar.GetDiscriminatorsForTypeAndSubTypes(typeof(Cat)).Should().NotContainNulls();

            // behavior: GetActualType returns the nominal type when there is nothing to look up, the looked-up type otherwise, and throws for an unknown discriminator
            Type ActualType(IDiscriminatorConvention convention, BsonDocument document, Type nominalType)
            {
                using var reader = new BsonDocumentReader(new BsonDocument("v", document));
                reader.ReadStartDocument();
                reader.ReadName("v");
                return convention.GetActualType(reader, nominalType);
            }
            ActualType(hierarchical, new BsonDocument("_t", new BsonArray { "RootAnimal", "Cat", "Lion" }), typeof(RootAnimal)).Should().Be(typeof(Lion));
            ActualType(scalar, new BsonDocument("_t", "Lion"), typeof(RootAnimal)).Should().Be(typeof(Lion));
            ActualType(scalar, new BsonDocument("x", 1), typeof(RootAnimal)).Should().Be(typeof(RootAnimal));
            ActualType(scalar, new BsonDocument("_t", "Lion"), typeof(C)).Should().Be(typeof(C)); // C is not discriminated
            Assert.Throws<BsonSerializationException>(() => ActualType(scalar, new BsonDocument("_t", "NoSuchDiscriminator"), typeof(RootAnimal)));
            using (var reader = new BsonDocumentReader(new BsonDocument("v", 1)))
            {
                reader.ReadStartDocument();
                reader.ReadName("v");
                scalar.GetActualType(reader, typeof(RootAnimal)).Should().Be(typeof(RootAnimal)); // not a document
            }
        }

        [Fact]
        public void ObjectDiscriminatorConvention_should_have_the_expected_nullability()
        {
            var type = typeof(ObjectDiscriminatorConvention);
            StaticProperty(type, "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, "ElementName").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Equals", typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var getActualType = Method(type, "GetActualType", typeof(IBsonReader), typeof(Type));
            Return(getActualType).ReadState.Should().Be(NullabilityState.NotNull);
            Param(getActualType, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getActualType, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var getDiscriminator = Method(type, "GetDiscriminator", typeof(Type), typeof(Type));
            Return(getDiscriminator).ReadState.Should().Be(NullabilityState.Nullable);
            Param(getDiscriminator, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(getDiscriminator, 1).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: GetDiscriminator is the type name discriminator, which is null for a generic parameter in a well-known assembly
            var convention = new ObjectDiscriminatorConvention(CreateDomain(), "_t");
            ObjectDiscriminatorConvention.Instance.ElementName.Should().Be("_t");
            convention.Equals(null).Should().BeFalse();
            convention.GetDiscriminator(typeof(object), typeof(List<int>)).Should().Be((BsonValue)TypeNameDiscriminator.GetDiscriminator(typeof(List<int>)));
            convention.GetDiscriminator(typeof(object), typeof(List<>).GetGenericArguments()[0]).Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => convention.GetDiscriminator(typeof(object), null)).ParamName.Should().Be("type");

            // behavior: GetActualType returns a primitive type, the nominal type, a looked-up type, or throws for an unknown discriminator
            Type ActualType(BsonValue value, Type nominalType)
            {
                using var reader = new BsonDocumentReader(new BsonDocument("v", value));
                reader.ReadStartDocument();
                reader.ReadName("v");
                return convention.GetActualType(reader, nominalType);
            }
            ActualType("s", typeof(object)).Should().Be(typeof(string));
            ActualType(new BsonBinaryData(new byte[] { 1 }), typeof(object)).Should().Be(typeof(object)); // not a Guid subtype
            ActualType("s", typeof(int)).Should().Be(typeof(int)); // primitive type not assignable to the nominal type
            ActualType(new BsonDocument("x", 1), typeof(object)).Should().Be(typeof(object));
            ActualType(new BsonDocument("_t", "System.Collections.Generic.List`1[System.Int32]"), typeof(object)).Should().Be(typeof(List<int>));
            Assert.Throws<BsonSerializationException>(() => ActualType(new BsonDocument("_t", "No.Such.Type, NoSuchAssembly"), typeof(object)));
        }

        // ---- Remaining conventions (Task 6) ----

        public enum Color
        {
            Red,
            Green
        }

        public class ConventionTarget
        {
            public ObjectId Id { get; set; }
            public string Name { get; set; }
            public int Count { get; set; }
            public Color Color { get; set; }
            public Color[] Colors { get; set; }
            public object Payload { get; set; }
            public int Computed => Count + 1;
            public int Field;
            public BsonDocument Extra { get; set; }
            public string NotExtra { get; set; }
        }

        public class StringIdTarget
        {
            public string Id { get; set; }
            public string Other { get; set; }
        }

        public class IntIdTarget
        {
            public int Id { get; set; }
        }

        public class ImmutableTarget
        {
            public ImmutableTarget(int x, string name)
            {
                X = x;
                Name = name;
            }

            public int X { get; }
            public string Name { get; }
        }

        public class UnmatchedCreatorTarget
        {
            public UnmatchedCreatorTarget(int x, string unmatched)
            {
                X = x;
            }

            public int X { get; }
        }

        private static readonly (Type Type, string MethodName, Type MapType)[] s_task6Conventions =
        {
            (typeof(CamelCaseElementNameConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(EnumRepresentationConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(IgnoreExtraElementsConvention), "Apply", typeof(BsonClassMap)),
            (typeof(IgnoreIfDefaultConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(IgnoreIfNullConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(ImmutableTypeClassMapConvention), "Apply", typeof(BsonClassMap)),
            (typeof(LookupIdGeneratorConvention), "PostProcess", typeof(BsonClassMap)),
            (typeof(MemberDefaultValueConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(MemberNameElementNameConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(NamedExtraElementsMemberConvention), "Apply", typeof(BsonClassMap)),
            (typeof(NamedIdMemberConvention), "Apply", typeof(BsonClassMap)),
            (typeof(NamedParameterCreatorMapConvention), "Apply", typeof(BsonCreatorMap)),
            (typeof(NoIdMemberConvention), "PostProcess", typeof(BsonClassMap)),
            (typeof(ObjectSerializerAllowedTypesConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(ReadWriteMemberFinderConvention), "Apply", typeof(BsonClassMap)),
            (typeof(ResetClassMapConvention), "Apply", typeof(BsonClassMap)),
            (typeof(ResetMemberMapsConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(StringIdStoredAsObjectIdConvention), "Apply", typeof(BsonMemberMap)),
            (typeof(StringObjectIdIdGeneratorConvention), "PostProcess", typeof(BsonClassMap))
        };

        [Fact]
        public void Remaining_conventions_should_take_non_null_maps()
        {
            foreach (var (type, methodName, mapType) in s_task6Conventions)
            {
                Param(Method(type, methodName, mapType), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            // behavior: the convention receives a map and changes it; a null map throws NullReferenceException (unguarded, unchanged)
            var classMap = new BsonClassMap<ConventionTarget>(CreateDomain());
            var nameMap = classMap.MapProperty(c => c.Name);
            new CamelCaseElementNameConvention().Apply(nameMap);
            nameMap.ElementName.Should().Be("name");
            new MemberNameElementNameConvention().Apply(nameMap);
            nameMap.ElementName.Should().Be("Name");
            new IgnoreExtraElementsConvention(true).Apply(classMap);
            classMap.IgnoreExtraElements.Should().BeTrue();
            Assert.Throws<NullReferenceException>(() => new CamelCaseElementNameConvention().Apply(null));
            Assert.Throws<NullReferenceException>(() => new IgnoreExtraElementsConvention(true).Apply(null));
            Assert.Throws<NullReferenceException>(() => new NoIdMemberConvention().PostProcess(null));
        }

        [Fact]
        public void IgnoreIfNull_and_IgnoreIfDefault_conventions_should_handle_null_values_and_defaults()
        {
            var classMap = new BsonClassMap<ConventionTarget>(CreateDomain());
            var target = new ConventionTarget();
            var nameMap = classMap.MapProperty(c => c.Name);
            var countMap = classMap.MapProperty(c => c.Count);

            new IgnoreIfNullConvention(true).Apply(nameMap);
            nameMap.IgnoreIfNull.Should().BeTrue();
            nameMap.ShouldSerialize(target, null).Should().BeFalse();
            nameMap.ShouldSerialize(target, "x").Should().BeTrue();
            new IgnoreIfNullConvention(false).Apply(nameMap);
            nameMap.ShouldSerialize(target, null).Should().BeTrue();

            // a reference-type member's default value is null, so IgnoreIfDefault ignores null
            nameMap.DefaultValue.Should().BeNull();
            new IgnoreIfDefaultConvention(true).Apply(nameMap);
            nameMap.IgnoreIfDefault.Should().BeTrue();
            nameMap.ShouldSerialize(target, null).Should().BeFalse();
            nameMap.ShouldSerialize(target, "x").Should().BeTrue();

            new IgnoreIfDefaultConvention(true).Apply(countMap);
            countMap.DefaultValue.Should().Be(0);
            countMap.ShouldSerialize(target, 0).Should().BeFalse();
            countMap.ShouldSerialize(target, 1).Should().BeTrue();
        }

        [Fact]
        public void Reset_and_NoId_conventions_should_clear_nullable_state()
        {
            var classMap = new BsonClassMap<ConventionTarget>(CreateDomain());
            var nameMap = classMap.MapProperty(c => c.Name).SetElementName("n").SetDefaultValue("d").SetIdGenerator(ObjectIdGenerator.Instance).SetShouldSerializeMethod(o => false);
            new ResetMemberMapsConvention().Apply(nameMap);
            nameMap.ElementName.Should().Be("Name");
            nameMap.DefaultValue.Should().BeNull();
            nameMap.IdGenerator.Should().BeNull();
            nameMap.ShouldSerializeMethod.Should().BeNull();

            classMap.SetIgnoreExtraElements(false);
            classMap.SetDiscriminator("x");
            classMap.MapIdProperty(c => c.Id);
            classMap.MapExtraElementsProperty(c => c.Extra);
            new ResetClassMapConvention().Apply(classMap);
            classMap.IgnoreExtraElements.Should().BeTrue();
            classMap.Discriminator.Should().Be("ConventionTarget");
            classMap.IdMemberMap.Should().BeNull();
            classMap.ExtraElementsMemberMap.Should().BeNull();
            classMap.DeclaredMemberMaps.Should().BeEmpty();

            var noId = new NoIdMemberConvention();
            classMap.IdMemberMap.Should().BeNull();
            noId.PostProcess(classMap); // already null
            classMap.IdMemberMap.Should().BeNull();
            classMap.MapIdProperty(c => c.Id);
            classMap.IdMemberMap.Should().NotBeNull();
            noId.PostProcess(classMap);
            classMap.IdMemberMap.Should().BeNull();
        }

        [Fact]
        public void IdGenerator_conventions_should_handle_missing_id_members_and_generators()
        {
            var domain = CreateDomain();

            // LookupIdGenerator: no id member, a type without a registered generator, an existing generator, a looked-up generator
            var lookup = new LookupIdGeneratorConvention(domain);
            var noIdMap = new BsonClassMap<ConventionTarget>(domain);
            lookup.PostProcess(noIdMap);
            noIdMap.IdMemberMap.Should().BeNull();
            var intIdMap = new BsonClassMap<IntIdTarget>(domain);
            intIdMap.MapIdProperty(c => c.Id);
            lookup.PostProcess(intIdMap);
            intIdMap.IdMemberMap.IdGenerator.Should().BeNull();
            var objectIdMap = new BsonClassMap<ConventionTarget>(domain);
            objectIdMap.MapIdProperty(c => c.Id);
            lookup.PostProcess(objectIdMap);
            objectIdMap.IdMemberMap.IdGenerator.Should().BeSameAs(ObjectIdGenerator.Instance);
            var existing = new BsonClassMap<ConventionTarget>(domain);
            existing.MapIdProperty(c => c.Id).SetIdGenerator(BsonObjectIdGenerator.Instance);
            lookup.PostProcess(existing);
            existing.IdMemberMap.IdGenerator.Should().BeSameAs(BsonObjectIdGenerator.Instance);

            // StringObjectIdIdGenerator: no id member, a string id not represented as ObjectId, an ObjectId-represented string id
            var stringObjectId = new StringObjectIdIdGeneratorConvention();
            stringObjectId.PostProcess(new BsonClassMap<StringIdTarget>(domain));
            var plain = new BsonClassMap<StringIdTarget>(domain);
            plain.MapIdProperty(c => c.Id);
            stringObjectId.PostProcess(plain);
            plain.IdMemberMap.IdGenerator.Should().BeNull();
            var represented = new BsonClassMap<StringIdTarget>(domain);
            represented.MapIdProperty(c => c.Id).SetSerializer(new StringSerializer(BsonType.ObjectId));
            stringObjectId.PostProcess(represented);
            represented.IdMemberMap.IdGenerator.Should().BeSameAs(StringObjectIdGenerator.Instance);

            // StringIdStoredAsObjectId: only the id member, only strings, only the domain's default string serializer, only without a generator
            var storedAsObjectId = new StringIdStoredAsObjectIdConvention();
            var classMap = new BsonClassMap<StringIdTarget>(domain);
            var otherMap = classMap.MapProperty(c => c.Other);
            storedAsObjectId.Apply(otherMap); // not the id member (IdMemberMap is null)
            otherMap.GetSerializer().Should().BeSameAs(domain.LookupSerializer(typeof(string)));
            otherMap.IdGenerator.Should().BeNull();
            var idMap = classMap.MapIdProperty(c => c.Id);
            storedAsObjectId.Apply(idMap);
            idMap.GetSerializer().Should().BeOfType<StringSerializer>().Which.Representation.Should().Be(BsonType.ObjectId);
            idMap.IdGenerator.Should().BeSameAs(StringObjectIdGenerator.Instance);
            var withGenerator = new BsonClassMap<StringIdTarget>(domain);
            var withGeneratorId = withGenerator.MapIdProperty(c => c.Id).SetIdGenerator(NullIdChecker.Instance);
            storedAsObjectId.Apply(withGeneratorId);
            withGeneratorId.GetSerializer().Should().BeSameAs(domain.LookupSerializer(typeof(string)));
            var intId = new BsonClassMap<IntIdTarget>(domain).MapIdProperty(c => c.Id);
            storedAsObjectId.Apply(intId);
            intId.IdGenerator.Should().BeNull();
        }

        [Fact]
        public void MemberDefaultValueConvention_should_accept_a_null_default_value()
        {
            var constructor = Constructor(typeof(MemberDefaultValueConvention), BindingFlags.Public | BindingFlags.Instance, typeof(Type), typeof(object));
            Param(constructor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(constructor, 1).WriteState.Should().Be(NullabilityState.Nullable);

            // behavior: a null default value is set (not the Func overload); a non-matching or null type does nothing
            var classMap = new BsonClassMap<ConventionTarget>(CreateDomain());
            var nameMap = classMap.MapProperty(c => c.Name).SetDefaultValue("x");
            new MemberDefaultValueConvention(typeof(string), null).Apply(nameMap);
            nameMap.DefaultValue.Should().BeNull();
            var countMap = classMap.MapProperty(c => c.Count);
            new MemberDefaultValueConvention(typeof(int), 5).Apply(countMap);
            countMap.DefaultValue.Should().Be(5);
            new MemberDefaultValueConvention(typeof(string), "s").Apply(countMap);
            countMap.DefaultValue.Should().Be(5);
            new MemberDefaultValueConvention(null, 7).Apply(countMap);
            countMap.DefaultValue.Should().Be(5);
        }

        [Fact]
        public void EnumRepresentationConvention_should_have_the_expected_nullability()
        {
            Param(Constructor(typeof(EnumRepresentationConvention), BindingFlags.Public | BindingFlags.Instance, typeof(BsonType), typeof(bool)), 0).WriteState.Should().Be(NullabilityState.NotNull); // value type
            Param(Method(typeof(EnumRepresentationConvention), "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: enums are reconfigured; non-enums and (top level only) enum arrays keep their serializer
            Assert.Throws<ArgumentException>(() => new EnumRepresentationConvention(BsonType.Double)).ParamName.Should().Be("representation");
            var domain = CreateDomain();
            var classMap = new BsonClassMap<ConventionTarget>(domain);
            var colorMap = classMap.MapProperty(c => c.Color);
            new EnumRepresentationConvention(BsonType.String).Apply(colorMap);
            ((IRepresentationConfigurable)colorMap.GetSerializer()).Representation.Should().Be(BsonType.String);
            var nameMap = classMap.MapProperty(c => c.Name);
            new EnumRepresentationConvention(BsonType.String).Apply(nameMap);
            nameMap.GetSerializer().Should().BeSameAs(domain.LookupSerializer(typeof(string)));
            var colorsMap = classMap.MapProperty(c => c.Colors);
            var originalColorsSerializer = colorsMap.GetSerializer();
            new EnumRepresentationConvention(BsonType.String, topLevelOnly: true).Apply(colorsMap);
            colorsMap.GetSerializer().Should().BeSameAs(originalColorsSerializer);
            new EnumRepresentationConvention(BsonType.String, topLevelOnly: false).Apply(colorsMap);
            var itemSerializer = ((IChildSerializerConfigurable)colorsMap.GetSerializer()).ChildSerializer;
            ((IRepresentationConfigurable)itemSerializer).Representation.Should().Be(BsonType.String);
        }

        [Fact]
        public void ImmutableTypeClassMapConvention_should_map_immutable_types_only()
        {
            Param(Method(typeof(ImmutableTypeClassMapConvention), "Apply", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var domain = CreateDomain();
            var convention = new ImmutableTypeClassMapConvention();
            var mutable = new BsonClassMap<C>(domain);
            convention.Apply(mutable);
            mutable.CreatorMaps.Should().BeEmpty();
            mutable.DeclaredMemberMaps.Should().BeEmpty();

            var immutable = new BsonClassMap<ImmutableTarget>(domain);
            convention.Apply(immutable);
            immutable.CreatorMaps.Should().ContainSingle().Which.MemberInfo.Should().BeAssignableTo<ConstructorInfo>();
            immutable.DeclaredMemberMaps.Select(m => m.MemberName).Should().BeEquivalentTo("X", "Name");

            var anonymousValue = new { A = 1, B = (string)null };
            var anonymous = new BsonClassMap(domain, anonymousValue.GetType());
            convention.Apply(anonymous);
            anonymous.IsAnonymous.Should().BeTrue();
            anonymous.GetMemberMap("B").DefaultValue.Should().BeNull();
            anonymous.GetMemberMap("B").IsDefaultValueSpecified.Should().BeTrue(); // the (null) default value was set through SetDefaultValue(object)
            anonymous.GetMemberMap("A").DefaultValue.Should().Be(0);
        }

        [Fact]
        public void NamedExtraElementsMemberConvention_should_guard_names_and_tolerate_no_match()
        {
            var type = typeof(NamedExtraElementsMemberConvention);
            Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var parameterTypes in new[] { new[] { typeof(IEnumerable<string>) }, new[] { typeof(IEnumerable<string>), typeof(MemberTypes) }, new[] { typeof(IEnumerable<string>), typeof(BindingFlags) }, new[] { typeof(IEnumerable<string>), typeof(MemberTypes), typeof(BindingFlags) } })
            {
                var names = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, parameterTypes), 0);
                names.WriteState.Should().Be(NullabilityState.NotNull, parameterTypes.Length.ToString());
                names.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, parameterTypes.Length.ToString());
            }

            // behavior: names are guarded; a null name throws when applied; no match (or a match of the wrong type) leaves ExtraElementsMemberMap null
            Assert.Throws<ArgumentNullException>(() => new NamedExtraElementsMemberConvention((IEnumerable<string>)null)).ParamName.Should().Be("names");
            var domain = CreateDomain();
            Assert.Throws<ArgumentNullException>(() => new NamedExtraElementsMemberConvention((string)null).Apply(new BsonClassMap<ConventionTarget>(domain)));
            var classMap = new BsonClassMap<ConventionTarget>(domain);
            new NamedExtraElementsMemberConvention(new[] { "Missing", "NotExtra" }).Apply(classMap);
            classMap.ExtraElementsMemberMap.Should().BeNull();
            new NamedExtraElementsMemberConvention(new[] { "Missing", "Extra" }).Apply(classMap);
            classMap.ExtraElementsMemberMap.Should().NotBeNull();
            classMap.ExtraElementsMemberMap.MemberName.Should().Be("Extra");
        }

        [Fact]
        public void NamedIdMemberConvention_should_guard_names_and_tolerate_no_match()
        {
            var type = typeof(NamedIdMemberConvention);
            var paramsNames = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(string[])), 0);
            paramsNames.WriteState.Should().Be(NullabilityState.NotNull);
            paramsNames.ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var parameterTypes in new[] { new[] { typeof(IEnumerable<string>) }, new[] { typeof(IEnumerable<string>), typeof(MemberTypes) }, new[] { typeof(IEnumerable<string>), typeof(BindingFlags) }, new[] { typeof(IEnumerable<string>), typeof(MemberTypes), typeof(BindingFlags) } })
            {
                var names = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, parameterTypes), 0);
                names.WriteState.Should().Be(NullabilityState.NotNull, parameterTypes.Length.ToString());
                names.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull, parameterTypes.Length.ToString());
            }

            // behavior: a null names array is rejected by the guard; no match leaves IdMemberMap null; a match maps the id member
            Assert.Throws<ArgumentNullException>(() => new NamedIdMemberConvention((string[])null)).ParamName.Should().Be("names");
            Assert.Throws<ArgumentNullException>(() => new NamedIdMemberConvention((IEnumerable<string>)null)).ParamName.Should().Be("names");
            var domain = CreateDomain();
            var classMap = new BsonClassMap<ConventionTarget>(domain);
            new NamedIdMemberConvention("Missing").Apply(classMap);
            classMap.IdMemberMap.Should().BeNull();
            new NamedIdMemberConvention("Missing", "Id").Apply(classMap);
            classMap.IdMemberMap.Should().NotBeNull();
            classMap.IdMemberMap.MemberName.Should().Be("Id");
        }

        [Fact]
        public void NamedParameterCreatorMapConvention_should_tolerate_missing_member_info_and_arguments()
        {
            Param(Method(typeof(NamedParameterCreatorMapConvention), "Apply", typeof(BsonCreatorMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var domain = CreateDomain();
            var convention = new NamedParameterCreatorMapConvention();

            // a constructor whose parameters all match members gets its arguments
            var classMap = new BsonClassMap<ClassWithCreator>(domain);
            var constructorMap = classMap.MapConstructor(typeof(ClassWithCreator).GetConstructor(new[] { typeof(int) }));
            constructorMap.Arguments.Should().BeNull();
            convention.Apply(constructorMap);
            constructorMap.Arguments.Should().ContainSingle().Which.Name.Should().Be("X");

            // a delegate creator (MemberInfo null) and an unmatched parameter leave Arguments null
            var delegateMap = classMap.MapCreator(new Func<int, ClassWithCreator>(x => new ClassWithCreator(x)));
            delegateMap.MemberInfo.Should().BeNull();
            convention.Apply(delegateMap);
            delegateMap.Arguments.Should().BeNull();
            var unmatchedMap = new BsonClassMap<UnmatchedCreatorTarget>(domain).MapConstructor(typeof(UnmatchedCreatorTarget).GetConstructors().Single());
            convention.Apply(unmatchedMap);
            unmatchedMap.Arguments.Should().BeNull();

            // existing arguments are kept
            var explicitMap = new BsonClassMap<ImmutableTarget>(domain).MapConstructor(typeof(ImmutableTarget).GetConstructors().Single(), "X", "Name");
            var explicitArguments = explicitMap.Arguments;
            convention.Apply(explicitMap);
            explicitMap.Arguments.Should().BeSameAs(explicitArguments);
        }

        [Fact]
        public void ObjectSerializerAllowedTypesConvention_should_treat_a_null_delegate_as_the_default()
        {
            var type = typeof(ObjectSerializerAllowedTypesConvention);
            foreach (var name in new[] { "AllowAllTypes", "AllowNoTypes", "AllowOnlyDefaultFrameworkTypes" })
            {
                StaticProperty(type, name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Return(Method(type, "GetAllowAllCallingAssemblyAndDefaultFrameworkTypesConvention")).ReadState.Should().Be(NullabilityState.NotNull);
            var single = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(Func<Type, bool>)), 0);
            single.WriteState.Should().Be(NullabilityState.Nullable);
            single.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            var pair = Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(Func<Type, bool>), typeof(Func<Type, bool>));
            Param(pair, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(pair, 1).WriteState.Should().Be(NullabilityState.Nullable);
            var types = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(IEnumerable<Type>)), 0);
            types.WriteState.Should().Be(NullabilityState.NotNull);
            types.GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.NotNull);
            var typePair = Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(IEnumerable<Type>), typeof(IEnumerable<Type>));
            Param(typePair, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(typePair, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var assemblies = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(Assembly[])), 0);
            assemblies.WriteState.Should().Be(NullabilityState.NotNull);
            assemblies.ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: a null delegate means "default framework types" (or none when those are excluded); type collections are required
            var domain = CreateDomain();
            ObjectSerializer Applied(ObjectSerializerAllowedTypesConvention convention)
            {
                var memberMap = new BsonClassMap<ConventionTarget>(domain).MapProperty(c => c.Payload);
                memberMap.GetSerializer().Should().BeOfType<ObjectSerializer>(); // the domain's object serializer
                convention.Apply(memberMap);
                return memberMap.GetSerializer().Should().BeOfType<ObjectSerializer>().Subject;
            }
            var defaulted = Applied(new ObjectSerializerAllowedTypesConvention((Func<Type, bool>)null));
            defaulted.AllowedDeserializationTypes.Should().BeSameAs(ObjectSerializer.DefaultAllowedTypes);
            defaulted.AllowedSerializationTypes.Should().BeSameAs(ObjectSerializer.DefaultAllowedTypes);
            var none = Applied(new ObjectSerializerAllowedTypesConvention((Func<Type, bool>)null, (Func<Type, bool>)null) { AllowDefaultFrameworkTypes = false });
            none.AllowedDeserializationTypes.Should().BeSameAs(ObjectSerializer.NoAllowedTypes);
            none.AllowedSerializationTypes.Should().BeSameAs(ObjectSerializer.NoAllowedTypes);
            var custom = Applied(new ObjectSerializerAllowedTypesConvention(t => t == typeof(C), null));
            custom.AllowedDeserializationTypes(typeof(C)).Should().BeTrue();
            custom.AllowedSerializationTypes(typeof(C)).Should().BeFalse();
            custom.AllowedSerializationTypes(typeof(int)).Should().BeTrue();
            Assert.Throws<ArgumentNullException>(() => new ObjectSerializerAllowedTypesConvention((IEnumerable<Type>)null));
            // unguarded params array: construction with a null array does not throw (the delegate is lazy), unchanged
            new ObjectSerializerAllowedTypesConvention((Assembly[])null).Should().NotBeNull();

            // a non-object member keeps its serializer
            var countMap = new BsonClassMap<ConventionTarget>(domain).MapProperty(c => c.Count);
            var countSerializer = countMap.GetSerializer();
            ObjectSerializerAllowedTypesConvention.AllowAllTypes.Apply(countMap);
            countMap.GetSerializer().Should().BeSameAs(countSerializer);
        }

        [Fact]
        public void ReadWriteMemberFinderConvention_should_map_read_write_members_only()
        {
            Param(Method(typeof(ReadWriteMemberFinderConvention), "Apply", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var classMap = new BsonClassMap<ConventionTarget>(CreateDomain());
            new ReadWriteMemberFinderConvention().Apply(classMap);
            var names = classMap.DeclaredMemberMaps.Select(m => m.MemberName).ToList();
            names.Should().Contain(new[] { "Field", "Id", "Name", "Payload" });
            names.Should().NotContain("Computed");
            names.First().Should().Be("Field"); // fields before properties
        }

        // ---- Task 7: attributes ----

        private static MethodInfo DeclaredInstanceMethod(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, parameterTypes, null);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        private static BsonClassMap<T> AutoMapped<T>()
        {
            var classMap = new BsonClassMap<T>(CreateDomain());
            classMap.AutoMap();
            return classMap;
        }

        public sealed class MarkerStringSerializer : SerializerBase<string>
        {
        }

        public class AttributeTarget
        {
            [BsonId(IdGenerator = typeof(StringObjectIdGenerator), Order = 1)]
            public string Id { get; set; }

            [BsonElement(null, Order = 2)]
            public string NullNamed { get; set; }

            [BsonElement("")]
            public string EmptyNamed { get; set; }

            [BsonElement]
            public string Unnamed { get; set; }

            [BsonElement("n")]
            public string Named { get; set; }

            [BsonDefaultValue(null)]
            public string NullDefault { get; set; }

            [BsonDefaultValue("x")]
            public string XDefault { get; set; }

            [BsonIgnoreIfNull]
            public string IgnoredIfNull { get; set; }

            [BsonIgnoreIfDefault]
            public int IgnoredIfDefault { get; set; }

            [BsonRequired]
            public int Required { get; set; }

            [BsonIgnore]
            public string Ignored { get; set; }

            [BsonExtraElements]
            public BsonDocument Extra { get; set; }

            [BsonSerializer(typeof(MarkerStringSerializer))]
            public string CustomSerialized { get; set; }

            [BinaryVector(BinaryVectorDataType.Float32)]
            public float[] Vector { get; set; }
        }

        public class OptionsTarget
        {
            [BsonRepresentation(BsonType.String)]
            public int AsString { get; set; }

            [BsonRepresentation(BsonType.Array)]
            public Dictionary<string, int> DictionaryAsArray { get; set; }

            [BsonRepresentation(BsonType.String)]
            public int[] Numbers { get; set; }

            [BsonDateTimeOptions(DateOnly = true)]
            public DateTime Date { get; set; }

            [BsonDateTimeOptions(Kind = DateTimeKind.Local)]
            public DateTime Local { get; set; }

            [BsonDictionaryOptions(DictionaryRepresentation.ArrayOfArrays)]
            public Dictionary<string, int> Dictionary { get; set; }

            [BsonGuidRepresentation(GuidRepresentation.Standard)]
            public Guid Guid { get; set; }

            [BsonTimeSpanOptions(BsonType.String)]
            public TimeSpan Span { get; set; }

            [BsonDateOnlyOptions(BsonType.String)]
            public DateOnly Day { get; set; }

            [BsonTimeOnlyOptions(BsonType.String)]
            public TimeOnly Time { get; set; }
        }

        [BsonDiscriminator(null, RootClass = true, Required = true)]
        [BsonKnownTypes(typeof(DiscriminatedDerived))]
        [BsonIgnoreExtraElements(false, Inherited = true)]
        public class DiscriminatedBase
        {
            public int Id { get; set; }
        }

        [BsonDiscriminator("derived")]
        public class DiscriminatedDerived : DiscriminatedBase
        {
        }

        [BsonNoId]
        public class NoIdTarget
        {
            public int Id { get; set; }
        }

        public class AttributedCreatorTarget
        {
            // the parameter name matches no member, so only the attribute's argument names can map it
            [BsonConstructor("X")]
            public AttributedCreatorTarget(int value)
            {
                X = value;
            }

            public int X { get; }

            [BsonFactoryMethod("X")]
            public static AttributedCreatorTarget Create(int value) => new AttributedCreatorTarget(value);
        }

        [Fact]
        public void BsonDefaultValueAttribute_should_accept_a_null_default()
        {
            var type = typeof(BsonDefaultValueAttribute);
            Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(object)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Property(type, "DefaultValue").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: [BsonDefaultValue(null)] specifies a null default (the object overload of SetDefaultValue, not the Func one)
            new BsonDefaultValueAttribute(null).DefaultValue.Should().BeNull();
            var classMap = AutoMapped<AttributeTarget>();
            var nullDefault = classMap.GetMemberMap(nameof(AttributeTarget.NullDefault));
            nullDefault.IsDefaultValueSpecified.Should().BeTrue();
            nullDefault.DefaultValue.Should().BeNull();
            classMap.GetMemberMap(nameof(AttributeTarget.XDefault)).DefaultValue.Should().Be("x");
            classMap.GetMemberMap(nameof(AttributeTarget.Named)).IsDefaultValueSpecified.Should().BeFalse();
            var memberMap = new BsonClassMap<AttributeTarget>(CreateDomain()).MapProperty(t => t.XDefault).SetDefaultValue("y");
            new BsonDefaultValueAttribute(null).Apply(memberMap);
            memberMap.DefaultValue.Should().BeNull();
        }

        [Fact]
        public void BsonElementAttribute_should_treat_a_null_or_empty_name_as_the_member_name()
        {
            var type = typeof(BsonElementAttribute);
            Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(string)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Property(type, "ElementName").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: no name, a null name and an empty name keep the member name; the order is still applied
            new BsonElementAttribute().ElementName.Should().BeNull();
            new BsonElementAttribute(null).ElementName.Should().BeNull();
            var classMap = AutoMapped<AttributeTarget>();
            var nullNamed = classMap.GetMemberMap(nameof(AttributeTarget.NullNamed));
            nullNamed.ElementName.Should().Be("NullNamed");
            nullNamed.Order.Should().Be(2);
            classMap.GetMemberMap(nameof(AttributeTarget.EmptyNamed)).ElementName.Should().Be("EmptyNamed");
            classMap.GetMemberMap(nameof(AttributeTarget.Unnamed)).ElementName.Should().Be("Unnamed");
            classMap.GetMemberMap(nameof(AttributeTarget.Named)).ElementName.Should().Be("n");
        }

        [Fact]
        public void BsonDiscriminatorAttribute_should_treat_a_null_discriminator_as_unset()
        {
            var type = typeof(BsonDiscriminatorAttribute);
            Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(string)), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Property(type, "Discriminator").ReadState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Apply", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: a null discriminator keeps the class map's discriminator; RootClass/Required are still applied
            new BsonDiscriminatorAttribute().Discriminator.Should().BeNull();
            var domain = CreateDomain();
            var defaultDiscriminator = new BsonClassMap<DiscriminatedBase>(domain).Discriminator;
            var baseMap = new BsonClassMap<DiscriminatedBase>(domain);
            baseMap.AutoMap();
            baseMap.Discriminator.Should().Be(defaultDiscriminator);
            baseMap.IsRootClass.Should().BeTrue();
            baseMap.DiscriminatorIsRequired.Should().BeTrue();
            AutoMapped<DiscriminatedDerived>().Discriminator.Should().Be("derived");
            var classMap = new BsonClassMap<DiscriminatedBase>(domain);
            classMap.SetDiscriminator("d");
            new BsonDiscriminatorAttribute(null).Apply(classMap);
            classMap.Discriminator.Should().Be("d");
        }

        [Fact]
        public void BsonKnownTypesAttribute_should_require_known_types()
        {
            var type = typeof(BsonKnownTypesAttribute);
            var array = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(Type[])), 0);
            array.WriteState.Should().Be(NullabilityState.NotNull);
            array.ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(Type)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var knownTypes = Property(type, "KnownTypes");
            knownTypes.ReadState.Should().Be(NullabilityState.NotNull);
            knownTypes.ElementType.ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "Apply", typeof(BsonClassMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: known types are added; a null array or a null type throws NullReferenceException in Apply, unchanged
            AutoMapped<DiscriminatedBase>().KnownTypes.Should().Equal(typeof(DiscriminatedDerived));
            var classMap = new BsonClassMap<DiscriminatedBase>(CreateDomain());
            Assert.Throws<NullReferenceException>(() => new BsonKnownTypesAttribute((Type[])null).Apply(classMap));
            Assert.Throws<NullReferenceException>(() => new BsonKnownTypesAttribute((Type)null).Apply(classMap));
            classMap.KnownTypes.Should().BeEmpty();
        }

        [Fact]
        public void BsonConstructorAttribute_and_BsonFactoryMethodAttribute_should_treat_null_argument_names_as_none()
        {
            foreach (var type in new[] { typeof(BsonConstructorAttribute), typeof(BsonFactoryMethodAttribute) })
            {
                var names = Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(string[])), 0);
                names.WriteState.Should().Be(NullabilityState.Nullable, type.Name);
                names.ElementType.ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                var argumentNames = Property(type, "ArgumentNames");
                argumentNames.ReadState.Should().Be(NullabilityState.Nullable, type.Name);
                argumentNames.ElementType.ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Param(Method(type, "Apply", typeof(BsonCreatorMap)), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            // behavior: the names are applied; no names and a null array (the same state) leave the arguments unset
            new BsonConstructorAttribute().ArgumentNames.Should().BeNull();
            new BsonFactoryMethodAttribute().ArgumentNames.Should().BeNull();
            new BsonConstructorAttribute((string[])null).ArgumentNames.Should().BeNull();
            var classMap = AutoMapped<AttributedCreatorTarget>();
            classMap.CreatorMaps.Should().HaveCount(2);
            foreach (var creatorMap in classMap.CreatorMaps)
            {
                creatorMap.Arguments.Should().ContainSingle().Which.Name.Should().Be("X");
            }

            var domain = CreateDomain();
            var constructorMap = new BsonClassMap<AttributedCreatorTarget>(domain).MapConstructor(typeof(AttributedCreatorTarget).GetConstructor(new[] { typeof(int) }));
            new BsonConstructorAttribute().Apply(constructorMap);
            new BsonConstructorAttribute((string[])null).Apply(constructorMap);
            constructorMap.Arguments.Should().BeNull();
            new BsonConstructorAttribute("X").Apply(constructorMap);
            constructorMap.Arguments.Should().ContainSingle().Which.Name.Should().Be("X");
            var factoryMap = new BsonClassMap<AttributedCreatorTarget>(domain).MapFactoryMethod(typeof(AttributedCreatorTarget).GetMethod(nameof(AttributedCreatorTarget.Create)));
            new BsonFactoryMethodAttribute().Apply(factoryMap);
            new BsonFactoryMethodAttribute((string[])null).Apply(factoryMap);
            factoryMap.Arguments.Should().BeNull();
            new BsonFactoryMethodAttribute("X").Apply(factoryMap);
            factoryMap.Arguments.Should().ContainSingle().Which.Name.Should().Be("X");
        }

        [Fact]
        public void BsonIdAttribute_should_treat_a_null_IdGenerator_as_none()
        {
            var type = typeof(BsonIdAttribute);
            var idGenerator = Property(type, "IdGenerator");
            idGenerator.ReadState.Should().Be(NullabilityState.Nullable);
            idGenerator.WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            // behavior: an IdGenerator type is instantiated; a null IdGenerator leaves the member map's generator unset
            new BsonIdAttribute().IdGenerator.Should().BeNull();
            var classMap = AutoMapped<AttributeTarget>();
            classMap.IdMemberMap.Should().NotBeNull();
            classMap.IdMemberMap.MemberName.Should().Be(nameof(AttributeTarget.Id));
            classMap.IdMemberMap.IdGenerator.Should().BeOfType<StringObjectIdGenerator>();
            classMap.IdMemberMap.Order.Should().Be(1);
            var plainMap = new BsonClassMap<StringIdTarget>(CreateDomain());
            var otherMap = plainMap.MapProperty(t => t.Other);
            new BsonIdAttribute { IdGenerator = null }.Apply(otherMap);
            otherMap.IdGenerator.Should().BeNull();
            plainMap.IdMemberMap.Should().BeSameAs(otherMap);
        }

        [Fact]
        public void BsonSerializerAttribute_should_report_an_unset_serializer_type_as_null()
        {
            var type = typeof(BsonSerializerAttribute);
            Param(Constructor(type, BindingFlags.Public | BindingFlags.Instance, typeof(Type)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var serializerType = Property(type, "SerializerType");
            serializerType.ReadState.Should().Be(NullabilityState.Nullable);
            serializerType.WriteState.Should().Be(NullabilityState.Nullable);
            Param(Method(type, "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var createSerializer = DeclaredInstanceMethod(type, "CreateSerializer", typeof(Type), typeof(IBsonSerializationDomain));
            Return(createSerializer).ReadState.Should().Be(NullabilityState.NotNull);
            Param(createSerializer, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(createSerializer, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(DeclaredInstanceMethod(type, "CreateSerializer", typeof(Type))).ReadState.Should().Be(NullabilityState.NotNull);

            // behavior: the serializer type is instantiated; an unset serializer type throws ArgumentNullException in Apply, unchanged
            new BsonSerializerAttribute().SerializerType.Should().BeNull();
            AutoMapped<AttributeTarget>().GetMemberMap(nameof(AttributeTarget.CustomSerialized)).GetSerializer().Should().BeOfType<MarkerStringSerializer>();
            var memberMap = new BsonClassMap<AttributeTarget>(CreateDomain()).MapProperty(t => t.Named);
            Assert.Throws<ArgumentNullException>(() => new BsonSerializerAttribute().Apply(memberMap));
            Assert.Throws<ArgumentNullException>(() => new BsonSerializerAttribute { SerializerType = null }.Apply(memberMap));
            // a Nullable<T> serializer type makes Activator.CreateInstance return null, which SetSerializer rejects, unchanged
            Assert.Throws<ArgumentNullException>(() => new BsonSerializerAttribute(typeof(int?)).Apply(memberMap)).ParamName.Should().Be("serializer");
        }

        [Fact]
        public void BsonSerializationOptionsAttributes_should_take_and_return_non_null_serializers()
        {
            var baseType = typeof(BsonSerializationOptionsAttribute);
            Param(Method(baseType, "Apply", typeof(BsonMemberMap)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var type in new[] { baseType, typeof(BsonDateOnlyOptionsAttribute), typeof(BsonDateTimeOptionsAttribute), typeof(BsonDictionaryOptionsAttribute), typeof(BsonGuidRepresentationAttribute), typeof(BsonRepresentationAttribute), typeof(BsonTimeOnlyOptionsAttribute), typeof(BsonTimeSpanOptionsAttribute) })
            {
                var apply = DeclaredInstanceMethod(type, "Apply", typeof(IBsonSerializer));
                Param(apply, 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                Return(apply).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            // behavior: each attribute reconfigures its serializer (or a child serializer); an unsupported serializer throws NotSupportedException
            var classMap = AutoMapped<OptionsTarget>();
            IBsonSerializer Serializer(string name) => classMap.GetMemberMap(name).GetSerializer();
            Serializer(nameof(OptionsTarget.AsString)).Should().BeOfType<Int32Serializer>().Which.Representation.Should().Be(BsonType.String);
            ((IDictionaryRepresentationConfigurable)Serializer(nameof(OptionsTarget.DictionaryAsArray))).DictionaryRepresentation.Should().Be(DictionaryRepresentation.ArrayOfArrays);
            ((IChildSerializerConfigurable)Serializer(nameof(OptionsTarget.Numbers))).ChildSerializer.Should().BeOfType<Int32Serializer>().Which.Representation.Should().Be(BsonType.String);
            Serializer(nameof(OptionsTarget.Date)).Should().BeOfType<DateTimeSerializer>().Which.DateOnly.Should().BeTrue();
            Serializer(nameof(OptionsTarget.Local)).Should().BeOfType<DateTimeSerializer>().Which.Kind.Should().Be(DateTimeKind.Local);
            ((IDictionaryRepresentationConfigurable)Serializer(nameof(OptionsTarget.Dictionary))).DictionaryRepresentation.Should().Be(DictionaryRepresentation.ArrayOfArrays);
            Serializer(nameof(OptionsTarget.Guid)).Should().BeOfType<GuidSerializer>().Which.GuidRepresentation.Should().Be(GuidRepresentation.Standard);
            Serializer(nameof(OptionsTarget.Span)).Should().BeOfType<TimeSpanSerializer>().Which.Representation.Should().Be(BsonType.String);
            Serializer(nameof(OptionsTarget.Day)).Should().BeOfType<DateOnlySerializer>().Which.Representation.Should().Be(BsonType.String);
            Serializer(nameof(OptionsTarget.Time)).Should().BeOfType<TimeOnlySerializer>().Which.Representation.Should().Be(BsonType.String);
            var stringMap = new BsonClassMap<AttributeTarget>(CreateDomain()).MapProperty(t => t.Named);
            Assert.Throws<NotSupportedException>(() => new BsonTimeSpanOptionsAttribute(BsonType.String).Apply(stringMap));
        }

        [Fact]
        public void Map_attributes_without_reference_options_should_take_non_null_maps()
        {
            var applies = new (Type Type, string MethodName, Type MapType)[]
            {
                (typeof(BinaryVectorAttribute), "Apply", typeof(BsonMemberMap)),
                (typeof(BsonExtraElementsAttribute), "Apply", typeof(BsonMemberMap)),
                (typeof(BsonIgnoreExtraElementsAttribute), "Apply", typeof(BsonClassMap)),
                (typeof(BsonIgnoreIfDefaultAttribute), "Apply", typeof(BsonMemberMap)),
                (typeof(BsonIgnoreIfNullAttribute), "Apply", typeof(BsonMemberMap)),
                (typeof(BsonNoIdAttribute), "PostProcess", typeof(BsonClassMap)),
                (typeof(BsonRequiredAttribute), "Apply", typeof(BsonMemberMap))
            };
            foreach (var (type, methodName, mapType) in applies)
            {
                Param(Method(type, methodName, mapType), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            // behavior: each attribute configures the map during AutoMap; a null map throws NullReferenceException, unchanged
            var classMap = AutoMapped<AttributeTarget>();
            classMap.ExtraElementsMemberMap.Should().NotBeNull();
            classMap.ExtraElementsMemberMap.MemberName.Should().Be(nameof(AttributeTarget.Extra));
            classMap.GetMemberMap(nameof(AttributeTarget.IgnoredIfNull)).IgnoreIfNull.Should().BeTrue();
            classMap.GetMemberMap(nameof(AttributeTarget.IgnoredIfDefault)).IgnoreIfDefault.Should().BeTrue();
            classMap.GetMemberMap(nameof(AttributeTarget.Required)).IsRequired.Should().BeTrue();
            classMap.GetMemberMap(nameof(AttributeTarget.Ignored)).Should().BeNull();
            classMap.GetMemberMap(nameof(AttributeTarget.Vector)).GetSerializer().Should().BeOfType<ArrayAsBinaryVectorSerializer<float>>();
            var baseMap = AutoMapped<DiscriminatedBase>();
            baseMap.IgnoreExtraElements.Should().BeFalse();
            baseMap.IgnoreExtraElementsIsInherited.Should().BeTrue();
            AutoMapped<NoIdTarget>().IdMemberMap.Should().BeNull();
            AutoMapped<IntIdTarget>().IdMemberMap.Should().NotBeNull();
            typeof(BsonIdAttribute).GetCustomAttribute<BsonMemberMapAttributeUsageAttribute>().AllowMultipleMembers.Should().BeFalse();
            new BsonMemberMapAttributeUsageAttribute().AllowMultipleMembers.Should().BeTrue();
            Assert.Throws<NullReferenceException>(() => new BsonRequiredAttribute().Apply(null));
            Assert.Throws<NullReferenceException>(() => new BsonNoIdAttribute().PostProcess(null));
        }
    }
}
#endif
