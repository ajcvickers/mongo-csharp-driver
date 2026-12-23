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
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Linq;
using MongoDB.Driver.Linq.Linq3Implementation;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests
{
    // Contract tests for the nullable rollout of the MongoDB.Driver public LINQ surface and Mql (Pass 1n): annotations
    // that encode a deliberate decision must be visible to consumers through reflection. These tests never connect to a
    // server (queryables are built over Moq collections and databases and are never executed) and register nothing
    // globally except the default-registry caches that normal driver use also fills.
    public class NullableRootLinqMqlContractTests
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

        private static void CheckPosition(NullabilityInfo info, string key, ICollection<string> visited, ICollection<string> failures, string[] nullable, bool checkWriteState = false)
        {
            if (info.Type.IsValueType || info.Type.IsGenericParameter)
            {
                return;
            }

            visited.Add(key);
            var expected = nullable.Contains(key) ? NullabilityState.Nullable : NullabilityState.NotNull;
            if (info.ReadState != expected)
            {
                failures.Add($"{key} is {info.ReadState}, expected {expected}");
            }

            if (checkWriteState && info.WriteState != expected)
            {
                failures.Add($"{key} write state is {info.WriteState}, expected {expected}");
            }

            foreach (var failure in NestedNotNotNull(info, key))
            {
                failures.Add(failure);
            }
        }

        // every reference-typed position of the public and protected members declared by the types (properties, fields,
        // method and constructor parameters and results), keyed "Type.Property", "Type.Method(parameter)", "Type.Method()" (return)
        private static List<string> Sweep(IEnumerable<Type> types, string[] nullable, ICollection<string> failures)
        {
            var visited = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static bool IsVisible(MethodBase m) => m != null && (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly);
            foreach (var type in types)
            {
                foreach (var property in type.GetProperties(flags).Where(p => IsVisible(p.GetMethod)))
                {
                    CheckPosition(__context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable, checkWriteState: IsVisible(property.SetMethod));
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum && (f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly)))
                {
                    CheckPosition(__context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable);
                }

                var methods = type.GetMethods(flags).Where(m => IsVisible(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(flags).Where(IsVisible)))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(__context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures, nullable);
                    }

                    foreach (var parameter in method.GetParameters())
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})", visited, failures, nullable);
                    }
                }
            }

            return visited;
        }

        private static IMongoClient CreateClient() => Mock.Of<IMongoClient>();

        private static IMongoDatabase CreateDatabase(IMongoClient client)
        {
            var database = Mock.Of<IMongoDatabase>();
            Mock.Get(database).SetupGet(d => d.Client).Returns(client);
            Mock.Get(database).SetupGet(d => d.Settings).Returns(new MongoDatabaseSettings());
            Mock.Get(database).SetupGet(d => d.DatabaseNamespace).Returns(new DatabaseNamespace("d"));
            return database;
        }

        private static IMongoCollection<TDocument> CreateCollection<TDocument>(IMongoClient client)
        {
            var collection = Mock.Of<IMongoCollection<TDocument>>();
            Mock.Get(collection).SetupGet(c => c.Database).Returns(CreateDatabase(client));
            Mock.Get(collection).SetupGet(c => c.Settings).Returns(new MongoCollectionSettings());
            Mock.Get(collection).SetupGet(c => c.CollectionNamespace).Returns(new CollectionNamespace("d", "c"));
            Mock.Get(collection).SetupGet(c => c.DocumentSerializer).Returns(BsonSerializer.LookupSerializer<TDocument>());
            return collection;
        }

        public class C
        {
            public int Id { get; set; }
            public int X { get; set; }
            public string S { get; set; }
            public int[] A { get; set; }
        }

        // ---- Task 1: leaf types, query-provider plumbing and the LINQ adapter ----

        // every public type declared in the 9 Task 1 files (LinqProviderAdapter declares none)
        private static readonly Type[] __linqLeafTypes =
        {
            typeof(DateTimeUnit), typeof(WindowTimeUnit), typeof(ExponentialMovingAverageWeighting), typeof(ExponentialMovingAverageAlphaWeighting),
            typeof(ExponentialMovingAveragePositionalWeighting), typeof(LookupResult<,>), typeof(ExpressionNotSupportedException),
            typeof(IMongoQueryProvider), typeof(IQueryableExtensions), typeof(MongoDBMath)
        };

        // the only reference-typed positions that are nullable: the logged stages are null until the query executes
        private static readonly string[] __linqLeafNullable =
        {
            "IMongoQueryProvider.LoggedStages", "IQueryableExtensions.GetLoggedStages()"
        };

        [Fact]
        public void Linq_leaf_and_provider_types_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = Sweep(__linqLeafTypes, __linqLeafNullable, failures);

            failures.Should().BeEmpty();
            visited.Should().Contain(__linqLeafNullable, "every allow-listed position exists");
            visited.Should().Contain(new[]
            {
                "DateTimeUnit.Day", "DateTimeUnit.WeekStartingMonday", "DateTimeUnit.Year", "DateTimeUnit.StartOfWeek", "DateTimeUnit.Unit",
                "ExponentialMovingAverageWeighting.Alpha()", "ExponentialMovingAverageWeighting.N()",
                "LookupResult`2.Results",
                "ExpressionNotSupportedException..ctor(message)", "ExpressionNotSupportedException..ctor(expression)",
                "ExpressionNotSupportedException..ctor(containingExpression)", "ExpressionNotSupportedException..ctor(because)",
                "IMongoQueryProvider.ExecuteAsync(expression)", "IMongoQueryProvider.ExecuteAsync()",
                "IQueryableExtensions.GetClient(source)", "IQueryableExtensions.GetClient()", "IQueryableExtensions.GetLoggedStages(source)",
                "IQueryableExtensions.GetMongoQueryProvider(source)", "IQueryableExtensions.GetMongoQueryProvider()"
            });
            // 16 static units + StartOfWeek + Unit, 2 weighting factories, Results, 9 constructor parameters (5 constructors),
            // LoggedStages + ExecuteAsync parameter and result, 3 extension methods x (receiver + result)
            visited.Should().HaveCount(18 + 2 + 1 + 9 + 3 + 6);
        }

        [Fact]
        public void Linq_leaf_types_generic_and_overridable_positions()
        {
            // the caller-chosen generics stay bare (raw flag 1, not annotated)
            var local = typeof(LookupResult<,>).GetProperty(nameof(LookupResult<int, int>.Local));
            NullableFlag(local.CustomAttributes, local, 0).Should().Be(1);
            var results = typeof(LookupResult<,>).GetProperty(nameof(LookupResult<int, int>.Results));
            NullableFlag(results.CustomAttributes, results, 0).Should().Be(1, "the array is non-null");
            NullableFlag(results.CustomAttributes, results, 1).Should().Be(1, "the TResult elements are bare");
            var executeAsync = typeof(IMongoQueryProvider).GetMethod(nameof(IMongoQueryProvider.ExecuteAsync));
            NullableFlag(executeAsync.ReturnParameter, 0).Should().Be(1, "the Task is non-null");
            NullableFlag(executeAsync.ReturnParameter, 1).Should().Be(1, "Task<TResult> is bare (IQueryProvider.Execute<TResult> precedent)");

            // public interface and abstract members carry no flow attributes (net472 polyfills are internal)
            foreach (var member in new MethodInfo[]
                     {
                         typeof(DateTimeUnit).GetProperty(nameof(DateTimeUnit.StartOfWeek)).GetMethod,
                         typeof(DateTimeUnit).GetProperty(nameof(DateTimeUnit.Unit)).GetMethod,
                         typeof(IMongoQueryProvider).GetProperty(nameof(IMongoQueryProvider.LoggedStages)).GetMethod,
                         executeAsync
                     })
            {
                FlowAttributes(member.ReturnParameter).Should().BeEmpty(member.Name);
                foreach (var parameter in member.GetParameters())
                {
                    FlowAttributes(parameter).Should().BeEmpty($"{member.Name}({parameter.Name})");
                }
            }

            // no serialization constructor (none existed before; none is added)
            typeof(ExpressionNotSupportedException).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Should().BeEmpty();
            typeof(ExpressionNotSupportedException).GetConstructors().Should().HaveCount(5);
        }

        [Fact]
        public void Linq_leaf_types_internal_members()
        {
            // UnitOnlyDayTimeUnit throws instead of returning a null StartOfWeek; WeekWithStartOfWeekDayTimeUnit's creators pass literals
            AssertParameters(typeof(UnitOnlyDayTimeUnit).GetConstructors().Single());
            AssertParameters(typeof(WeekWithStartOfWeekDayTimeUnit).GetConstructors().Single());
            foreach (var type in new[] { typeof(UnitOnlyDayTimeUnit), typeof(WeekWithStartOfWeekDayTimeUnit) })
            {
                Property(type, nameof(DateTimeUnit.StartOfWeek)).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Property(type, nameof(DateTimeUnit.Unit)).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Return(Method(type, nameof(ToString), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
                Field(type, type == typeof(UnitOnlyDayTimeUnit) ? "_unit" : "_startOfWeek").ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            Return(Method(typeof(WindowTimeUnitExtensions), nameof(WindowTimeUnitExtensions.Render), typeof(WindowTimeUnit))).ReadState.Should().Be(NullabilityState.NotNull);

            // LookupResultSerializer: Activator results are non-null, TryGetMemberSerializationInfo copies the Bson interface
            var create = Method(typeof(LookupResultSerializer), nameof(LookupResultSerializer.Create), typeof(IBsonSerializer), typeof(IBsonSerializer));
            AssertParameters(create);
            Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            var serializerType = typeof(LookupResultSerializer<,>);
            AssertParameters(serializerType.GetConstructors().Single());
            Field(serializerType, "_localSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            Field(serializerType, "_resultsSerializer").ReadState.Should().Be(NullabilityState.NotNull);
            var tryGet = Methods(serializerType, nameof(IBsonDocumentSerializer.TryGetMemberSerializationInfo)).Single();
            AssertParameters(tryGet, "serializationInfo");
            FlowAttributes(tryGet.GetParameters()[1]).Should().Equal("NotNullWhenAttribute(True)");
            AssertInterfaceParity(typeof(LookupResultSerializer<int, string>), typeof(IBsonDocumentSerializer));
        }

        [Fact]
        public void IMongoQueryProviderInternal_members()
        {
            var type = typeof(IMongoQueryProviderInternal);
            // N5: null only for the internal Lookup-pipeline provider, which has neither a collection nor a database
            Property(type, nameof(IMongoQueryProviderInternal.Client)).ReadState.Should().Be(NullabilityState.Nullable);
            // null for database queryables
            Property(type, nameof(IMongoQueryProviderInternal.CollectionNamespace)).ReadState.Should().Be(NullabilityState.Nullable);
            // guarded or assigned from non-null sources in every constructor
            Property(type, nameof(IMongoQueryProviderInternal.PipelineInputSerializer)).ReadState.Should().Be(NullabilityState.NotNull);
            Property(type, nameof(IMongoQueryProviderInternal.SerializationDomain)).ReadState.Should().Be(NullabilityState.NotNull);
            // AddMissingOptionsFrom returns null when neither the options nor the client settings set translation options
            Return(Method(type, nameof(IMongoQueryProviderInternal.GetTranslationOptions), Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void LinqProviderAdapter_signatures()
        {
            var type = typeof(LinqProviderAdapter);
            var methods = type.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.DeclaringType == type && !m.Name.Contains('<'))
                .ToArray();
            methods.Should().HaveCount(11);

            foreach (var method in methods)
            {
                string[] nullable = method.Name switch
                {
                    nameof(LinqProviderAdapter.AsQueryable) => new[] { "session" },
                    nameof(LinqProviderAdapter.TranslateExpressionToAggregateExpression) => new[] { "translationOptions", "contextData" },
                    nameof(LinqProviderAdapter.TranslateExpressionToField) => new[] { "translationOptions", "subPathRoot" },
                    _ => new[] { "translationOptions" }
                };
                AssertParameters(method, nullable);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, method.Name);
                NestedNotNotNull(Return(method), method.Name).Should().BeEmpty();
            }

            // the options of AsQueryable are non-null: both callers coalesce aggregateOptions ?? new AggregateOptions()
            foreach (var asQueryable in Methods(type, nameof(LinqProviderAdapter.AsQueryable)))
            {
                Param(asQueryable, "options").ReadState.Should().Be(NullabilityState.NotNull);
                Param(asQueryable, 1).ReadState.Should().Be(NullabilityState.Nullable);
            }
        }

        [Fact]
        public void Linq_provider_behavior()
        {
            var client = CreateClient();
            var collectionQueryable = CreateCollection<C>(client).AsQueryable();
            var databaseQueryable = CreateDatabase(client).AsQueryable();

            // the logged stages are null until the query executes
            collectionQueryable.GetLoggedStages().Should().BeNull();
            ((IMongoQueryProvider)collectionQueryable.Provider).LoggedStages.Should().BeNull();
            databaseQueryable.GetLoggedStages().Should().BeNull();

            collectionQueryable.GetClient().Should().BeSameAs(client);
            databaseQueryable.GetClient().Should().BeSameAs(client);
            collectionQueryable.GetMongoQueryProvider().Should().BeSameAs(collectionQueryable.Provider);

            var collectionProvider = (IMongoQueryProviderInternal)collectionQueryable.Provider;
            collectionProvider.CollectionNamespace.Should().Be(new CollectionNamespace("d", "c"));
            collectionProvider.PipelineInputSerializer.Should().NotBeNull();
            collectionProvider.SerializationDomain.Should().NotBeNull();
            ((IMongoQueryProviderInternal)databaseQueryable.Provider).CollectionNamespace.Should().BeNull();
            ((IMongoQueryProviderInternal)databaseQueryable.Provider).PipelineInputSerializer.Should().BeSameAs(NoPipelineInputSerializer.Instance);

            // the internal Lookup-pipeline provider (N5 exception): no client, no collection namespace, no translation options
            var lookupProvider = new MongoQueryProvider<C>(BsonSerializer.DefaultSerializationDomain, BsonSerializer.LookupSerializer<C>(), session: null, options: null);
            lookupProvider.Client.Should().BeNull();
            lookupProvider.CollectionNamespace.Should().BeNull();
            lookupProvider.GetTranslationOptions().Should().BeNull();
            new MongoQuery<C, C>(lookupProvider).GetClient().Should().BeNull();

            // a null session is the implicit session
            var sessionless = LinqProviderAdapter.AsQueryable(CreateCollection<C>(client), session: null, new AggregateOptions());
            ((MongoQueryProvider)sessionless.Provider).Session.Should().BeNull();
            ((MongoQueryProvider)LinqProviderAdapter.AsQueryable(CreateDatabase(client), session: null, new AggregateOptions()).Provider).Session.Should().BeNull();

            // receivers are guarded and must be MongoDB queryables
            var notMongo = new int[0].AsQueryable();
            Record.Exception(() => notMongo.GetClient()).Should().BeOfType<ArgumentException>().Subject.ParamName.Should().Be("source");
            Record.Exception(() => notMongo.GetMongoQueryProvider()).Should().BeOfType<ArgumentException>().Subject.ParamName.Should().Be("source");
            Record.Exception(() => notMongo.GetLoggedStages()).Should().BeOfType<ArgumentException>().Subject.ParamName.Should().Be("source");
            Record.Exception(() => ((IQueryable<int>)null).GetLoggedStages()).Should().BeOfType<ArgumentNullException>().Subject.ParamName.Should().Be("source");
        }

        [Fact]
        public void LinqProviderAdapter_behavior()
        {
            var serializationDomain = BsonSerializer.DefaultSerializationDomain;
            var serializer = serializationDomain.SerializerRegistry.GetSerializer<C>();

            LinqProviderAdapter.TranslateExpressionToAggregateExpression((Expression<Func<C, int>>)(c => c.X), serializer, serializationDomain, translationOptions: null)
                .Should().Be(new BsonString("$X"));
            LinqProviderAdapter.TranslateExpressionToAggregateExpression((Expression<Func<C, int>>)(c => c.X), serializer, serializationDomain, translationOptions: null, contextData: null)
                .Should().Be(new BsonString("$X"));

            // the identity projection has a null document
            var identity = LinqProviderAdapter.TranslateExpressionToProjection((Expression<Func<C, C>>)(c => c), serializer, serializationDomain, translationOptions: null);
            identity.Document.Should().BeNull();
            identity.ProjectionSerializer.Should().BeSameAs(serializer);
            LinqProviderAdapter.TranslateExpressionToFindProjection((Expression<Func<C, C>>)(c => c), serializer, serializationDomain, translationOptions: null).Document.Should().BeNull();

            // a null subPathRoot leaves the path alone
            var field = LinqProviderAdapter.TranslateExpressionToField((LambdaExpression)(Expression<Func<C, string>>)(c => c.S), serializer, serializationDomain, translationOptions: null, subPathRoot: null);
            field.FieldName.Should().Be("S");
            var typedField = LinqProviderAdapter.TranslateExpressionToField((Expression<Func<C, int[]>>)(c => c.A), serializer, serializationDomain, translationOptions: null, allowScalarValueForArrayField: false, subPathRoot: null);
            typedField.FieldName.Should().Be("A");
            typedField.FieldSerializer.Should().NotBeNull();
            typedField.ValueSerializer.Should().NotBeNull();

            LinqProviderAdapter.TranslateExpressionToFilter((Expression<Func<C, bool>>)(c => c.X == 1), serializer, serializationDomain, translationOptions: null)
                .Should().Be(BsonDocument.Parse("{ X : 1 }"));
            LinqProviderAdapter.TranslateExpressionToElemMatchFilter((Expression<Func<int, bool>>)(x => x > 1), Int32Serializer.Instance, serializationDomain, translationOptions: null)
                .Should().Be(BsonDocument.Parse("{ $gt : 1 }"));
            LinqProviderAdapter.TranslateExpressionToSetStage((Expression<Func<C, C>>)(c => new C { X = 1 }), serializer, serializationDomain, translationOptions: null)
                .Should().Be(BsonDocument.Parse("{ $set : { X : 1 } }"));
        }

        [Fact]
        public void Linq_leaf_types_behavior()
        {
            // StartOfWeek throws instead of returning null for the unit-only units
            Record.Exception(() => DateTimeUnit.Day.StartOfWeek).Should().BeOfType<InvalidOperationException>();
            DateTimeUnit.Day.Unit.Should().Be("day");
            DateTimeUnit.Day.ToString().Should().Be("day");
            DateTimeUnit.WeekStartingMonday.StartOfWeek.Should().Be("monday");
            DateTimeUnit.WeekStartingMonday.Unit.Should().Be("week");
            DateTimeUnit.WeekStartingMonday.ToString().Should().Be("week:monday");
            WindowTimeUnit.Hour.Render().Should().Be(new BsonString("hour"));
            ExponentialMovingAverageWeighting.Alpha(0.5).Alpha.Should().Be(0.5);
            ExponentialMovingAverageWeighting.N(3).N.Should().Be(3);
            MongoDBMath.RadiansToDegrees(MongoDBMath.DegreesToRadians(90.0)).Should().BeApproximately(90.0, 1e-9);

            // the message formats the expression (a null expression would print as empty; every creator passes one)
            new ExpressionNotSupportedException(Expression.Constant(1)).Message.Should().Be("Expression not supported: 1.");
            new ExpressionNotSupportedException(Expression.Constant(1), because: "x").Message.Should().Be("Expression not supported: 1 because x.");
            new ExpressionNotSupportedException(Expression.Constant(1), Expression.Constant(2)).Message.Should().Be("Expression not supported: 1 in 2.");
            new ExpressionNotSupportedException(Expression.Constant(1), Expression.Constant(2), "x").Message.Should().Be("Expression not supported: 1 in 2 because x.");
            new ExpressionNotSupportedException("m").Message.Should().Be("m");

            // the results array is always deserialized (an empty $lookup match is [])
            var lookupSerializer = (LookupResultSerializer<int, string>)LookupResultSerializer.Create(Int32Serializer.Instance, new StringSerializer());
            using (var reader = new BsonDocumentReader(BsonDocument.Parse("{ _local : 1, _results : [] }")))
            {
                var result = lookupSerializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
                result.Local.Should().Be(1);
                result.Results.Should().NotBeNull().And.BeEmpty();
            }

            lookupSerializer.TryGetMemberSerializationInfo("Results", out var resultsInfo).Should().BeTrue();
            resultsInfo.ElementName.Should().Be("_results");
            lookupSerializer.TryGetMemberSerializationInfo("Local", out var localInfo).Should().BeTrue();
            localInfo.ElementName.Should().Be("_local");
            Record.Exception(() => lookupSerializer.TryGetMemberSerializationInfo("Other", out _)).Should().BeOfType<ArgumentException>();
        }
    }
}
#endif
