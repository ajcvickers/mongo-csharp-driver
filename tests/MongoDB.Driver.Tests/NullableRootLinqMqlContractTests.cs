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
using MongoDB.Driver.Search;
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

        // the only reference-typed positions that are nullable: the logged stages are null until the query executes, and the
        // exception message (the 1e exception rule: every message parameter is string?; NotSupportedException tolerates null)
        private static readonly string[] __linqLeafNullable =
        {
            "IMongoQueryProvider.LoggedStages", "IQueryableExtensions.GetLoggedStages()", "ExpressionNotSupportedException..ctor(message)"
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
            new ExpressionNotSupportedException((string)null).Message.Should().NotBeNullOrEmpty("a null message falls back to the default text");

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

        // ---- Task 2: scalar LINQ stubs and Mql ----

        public class D
        {
            public int Id { get; set; }
            public int X { get; set; }
            public string S { get; set; }
            public string Name { get; set; }
            public DateTime Date { get; set; }
            public DateTime? MaybeDate { get; set; }
            public List<string> Tags { get; set; }
            public BsonDocument Doc { get; set; }
        }

        // the 5 Task 2 classes (all LINQ-only stubs)
        private static readonly Type[] __scalarStubTypes =
        {
            typeof(Mql), typeof(DateTimeExtensions), typeof(NullableDateTimeExtensions), typeof(StringExtensions), typeof(LinqExtensions)
        };

        // N1: the only nullable reference-typed positions, keyed "Type.Method#arity(parameter)" (a key covers every overload of that arity)
        private static readonly string[] __scalarStubNullable =
        {
            // N1 (a) the 1k FilterDefinitionBuilder twins (U2): StringIn/StringNin/AnyStringIn/AnyStringNin x2 each, EncStr* x4
            "StringExtensions.StringIn#2(s)", "StringExtensions.StringNin#2(s)", "StringExtensions.AnyStringIn#2(s)", "StringExtensions.AnyStringNin#2(s)",
            "Mql.EncStrContains#2(input)", "Mql.EncStrEndsWith#2(input)", "Mql.EncStrNormalizedEq#2(input)", "Mql.EncStrStartsWith#2(input)",
            // N1 (b) the translator omits a null constant, or the XML doc says "can be null"
            "DateTimeExtensions.ToString#3(format)", "DateTimeExtensions.ToString#3(timezone)", "DateTimeExtensions.Week#2(timezone)",
            "NullableDateTimeExtensions.ToString#4(format)", "NullableDateTimeExtensions.ToString#4(timezone)", "NullableDateTimeExtensions.ToString#4(onNull)",
            // N1 (b) the translator's constant branch tolerates a null options (P3) / the serializer finder falls back to the registered serializer
            "Mql.Convert#2(options)", "Mql.Field#3(fieldSerializer)",
            // the 1j options shape (default null)
            "Mql.DeserializeEJson#2(options)", "Mql.SerializeEJson#2(options)",
            // N1 (d) a contract about null input: onNull exists for a null dateString
            "Mql.DateFromString#5(dateString)"
        };

        private static List<string> SweepStubs(IEnumerable<Type> types, string[] nullable, ICollection<string> failures)
        {
            var visited = new List<string>();
            foreach (var type in types)
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    var arity = method.GetParameters().Length;
                    CheckPosition(__context.Create(method.ReturnParameter), $"{type.Name}.{method.Name}#{arity}()", visited, failures, nullable);
                    foreach (var parameter in method.GetParameters())
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.{method.Name}#{arity}({parameter.Name})", visited, failures, nullable);
                    }
                }
            }

            return visited;
        }

        [Fact]
        public void Scalar_stubs_and_Mql_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepStubs(__scalarStubTypes, __scalarStubNullable, failures);

            failures.Should().BeEmpty();
            visited.Should().Contain(__scalarStubNullable, "every allow-listed position exists");
            // the 4 receiver keys cover 2 overloads each
            visited.Count(__scalarStubNullable.Contains).Should().Be(23);
            visited.Should().Contain(new[]
            {
                "Mql.Constant#2(serializer)", "Mql.DateFromString#1(dateString)", "Mql.DateFromString#2(dateString)", "Mql.DateFromString#3(dateString)",
                "Mql.DateFromString#5(format)", "Mql.DateFromString#5(timezone)", "Mql.EncStrContains#2(value)", "Mql.Field#3(fieldName)",
                "Mql.Hash#2()", "Mql.HexHash#2()", "Mql.SimilarityCosine#3(vector1)",
                "DateTimeExtensions.Add#4(timezone)", "DateTimeExtensions.Add#4(unit)", "DateTimeExtensions.Subtract#4(timezone)", "DateTimeExtensions.Truncate#4(timezone)",
                "DateTimeExtensions.ToString#3()", "NullableDateTimeExtensions.ToString#4()",
                "StringExtensions.StringIn#2(values)", "StringExtensions.AnyStringIn#2(values)", "StringExtensions.IndexOfBytes#2(s)", "StringExtensions.IndexOfBytes#2(value)",
                "StringExtensions.StrLenBytes#1(s)", "StringExtensions.SubstrBytes#3(s)", "StringExtensions.SubstrBytes#3()",
                "LinqExtensions.Inject#1(filter)"
            });
            visited.Count(k => k.StartsWith("DateTimeExtensions.") && k.EndsWith("(timezone)")).Should().Be(18, "16 non-null + ToString + Week");
            // Mql 31, DateTimeExtensions 29, NullableDateTimeExtensions 4, StringExtensions 25, LinqExtensions 1
            visited.Should().HaveCount(31 + 29 + 4 + 25 + 1);
        }

        [Fact]
        public void Scalar_stubs_and_Mql_generic_positions()
        {
            // N2: caller-chosen generic results and operands stay bare (raw flag 1); the options' type argument is bare too
            foreach (var name in new[] { nameof(Mql.Constant), nameof(Mql.Convert), nameof(Mql.DeserializeEJson), nameof(Mql.SerializeEJson), nameof(Mql.Field) })
            {
                foreach (var method in Methods(typeof(Mql), name))
                {
                    NullableFlag(method.ReturnParameter, 0).Should().Be(1, $"{name} result");
                    NullableFlag(method.GetParameters()[0], 0).Should().Be(1, $"{name} first operand");
                }
            }

            var convert = Methods(typeof(Mql), nameof(Mql.Convert)).Single();
            NullableFlag(convert.GetParameters()[1], 0).Should().Be(2, "ConvertOptions<TTo>? (P3)");
            NullableFlag(convert.GetParameters()[1], 1).Should().Be(1, "the TTo type argument is bare");
            var field = Methods(typeof(Mql), nameof(Mql.Field)).Single();
            NullableFlag(field.GetParameters()[2], 0).Should().Be(2, "IBsonSerializer<TField>? (falls back to the registered serializer)");
            NullableFlag(field.GetParameters()[2], 1).Should().Be(1, "the TField type argument is bare");
            var constantWithSerializer = Methods(typeof(Mql), nameof(Mql.Constant)).Single(m => m.GetParameters()[1].ParameterType != typeof(BsonType));
            NullableFlag(constantWithSerializer.GetParameters()[1], 0).Should().Be(1, "a null serializer is not supported (ExpressionNotSupportedException)");
            foreach (var name in new[] { nameof(Mql.DeserializeEJson), nameof(Mql.SerializeEJson) })
            {
                var options = Methods(typeof(Mql), name).Single().GetParameters()[1];
                NullableFlag(options, 0).Should().Be(2, $"{name} options (default null)");
                NullableFlag(options, 1).Should().Be(1, $"{name} options type argument is bare");
                options.HasDefaultValue.Should().BeTrue();
            }

            // the defaults are unchanged and no flow attribute is added anywhere
            foreach (var method in __scalarStubTypes.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)))
            {
                FlowAttributes(method.ReturnParameter).Should().BeEmpty(method.Name);
                foreach (var parameter in method.GetParameters())
                {
                    FlowAttributes(parameter).Should().BeEmpty($"{method.DeclaringType.Name}.{method.Name}({parameter.Name})");
                    parameter.HasDefaultValue.Should().Be(parameter.Name == "options" && method.Name.EndsWith("EJson"), $"{method.DeclaringType.Name}.{method.Name}({parameter.Name})");
                }
            }
        }

        [Fact]
        public void Scalar_stubs_twin_parity_with_FilterDefinitionBuilder()
        {
            var builder = typeof(FilterDefinitionBuilder<D>);
            foreach (var name in new[] { "StringIn", "StringNin", "AnyStringIn", "AnyStringNin" })
            {
                var stubs = Methods(typeof(StringExtensions), name);
                var twins = Methods(builder, name).Where(m => m.GetParameters()[0].ParameterType.IsGenericType && m.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(Expression<>)).ToArray();
                stubs.Should().HaveCount(2);
                twins.Should().HaveCount(2);
                foreach (var stub in stubs)
                {
                    var twin = twins.Single(t => t.GetParameters()[1].ParameterType == stub.GetParameters()[1].ParameterType);
                    var selectorResult = Param(twin, "field").GenericTypeArguments[0].GenericTypeArguments[1];
                    var receiver = Param(stub, "s");
                    receiver.ReadState.Should().Be(NullabilityState.Nullable, $"{name} receiver");
                    receiver.ReadState.Should().Be(selectorResult.ReadState, $"{name} receiver vs builder selector result");
                    GenericArgumentStates(receiver).Should().Equal(GenericArgumentStates(selectorResult), $"{name} receiver type arguments vs builder selector result");
                    stub.GetParameters()[1].Name.Should().Be(twin.GetParameters()[1].Name);
                    Param(stub, "values").ReadState.Should().Be(NullabilityState.NotNull);
                    Param(twin, "values").ReadState.Should().Be(NullabilityState.NotNull);
                    NestedNotNotNull(Param(stub, "values"), name).Should().BeEmpty();
                    NestedNotNotNull(Param(twin, "values"), name).Should().BeEmpty();
                }
            }

            foreach (var name in new[] { "EncStrContains", "EncStrEndsWith", "EncStrNormalizedEq", "EncStrStartsWith" })
            {
                var stub = Methods(typeof(Mql), name).Single();
                var twin = Methods(builder, name).Single(m => m.GetParameters()[0].ParameterType.IsGenericType && m.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(Expression<>));
                var selectorResult = Param(twin, "field").GenericTypeArguments[0].GenericTypeArguments[1];
                Param(stub, "input").ReadState.Should().Be(NullabilityState.Nullable, $"{name} input");
                Param(stub, "input").ReadState.Should().Be(selectorResult.ReadState, $"{name} input vs builder selector result");
                stub.GetParameters()[1].Name.Should().Be(twin.GetParameters()[1].Name).And.Be("value");
                Param(stub, "value").ReadState.Should().Be(NullabilityState.NotNull);
                Param(twin, "value").ReadState.Should().Be(NullabilityState.NotNull);
            }
        }

        [Fact]
        public void Scalar_stubs_and_Mql_behavior()
        {
            var serializationDomain = BsonSerializer.DefaultSerializationDomain;
            var serializer = serializationDomain.SerializerRegistry.GetSerializer<D>();
            BsonValue Render<TResult>(Expression<Func<D, TResult>> expression) =>
                LinqProviderAdapter.TranslateExpressionToAggregateExpression(expression, serializer, serializationDomain, translationOptions: null);
            BsonDocument RenderFilter(Expression<Func<D, bool>> expression) =>
                LinqProviderAdapter.TranslateExpressionToFilter(expression, serializer, serializationDomain, translationOptions: null);

            // null format/timezone/onNull constants are omitted (ToStringMethodToAggregationExpressionTranslator)
            Render(x => x.Date.ToString((string)null, (string)null)).Should().Be(BsonDocument.Parse("{ $dateToString : { date : '$Date' } }"));
            Render(x => x.Date.ToString("%Y", (string)null)).Should().Be(BsonDocument.Parse("{ $dateToString : { date : '$Date', format : '%Y' } }"));
            Render(x => x.MaybeDate.ToString(null, null, null)).Should().Be(BsonDocument.Parse("{ $dateToString : { date : '$MaybeDate' } }"));
            Render(x => x.MaybeDate.ToString("%Y", "UTC", "none")).Should().Be(BsonDocument.Parse("{ $dateToString : { date : '$MaybeDate', format : '%Y', timezone : 'UTC', onNull : 'none' } }"));
            // x.Date.ToString(null, null) still binds to the instance DateTime.ToString(string, IFormatProvider) (no CS0121), as at base
            Expression<Func<D, string>> instance = x => x.Date.ToString(null, null);
            ((MethodCallExpression)instance.Body).Method.DeclaringType.Should().Be(typeof(DateTime));

            // Week renders a null timezone constant as a null timezone (the "?" rests on the XML doc "can be null")
            Render(x => x.Date.Week(null)).Should().Be(BsonDocument.Parse("{ $week : { date : '$Date', timezone : null } }"));

            // Convert: a null options constant is the same as no options (ConvertMethodToAggregationExpressionTranslator constant branch)
            Render(x => Mql.Convert<string, int>(x.S, null)).Should().Be(BsonDocument.Parse("{ $toInt : '$S' }"));
            Render(x => Mql.DeserializeEJson<BsonDocument, BsonDocument>(x.Doc, null)).Should().Be(BsonDocument.Parse("{ $deserializeEJSON : { input : '$Doc' } }"));
            Render(x => Mql.SerializeEJson<BsonDocument, BsonDocument>(x.Doc, null)).Should().Be(BsonDocument.Parse("{ $serializeEJSON : { input : '$Doc' } }"));

            Render(x => Mql.DateFromString(x.S, "%Y", "UTC", null, null)).Should().Be(BsonDocument.Parse("{ $dateFromString : { dateString : '$S', format : '%Y', timezone : 'UTC', onError : null, onNull : null } }"));
            Render(x => Mql.EncStrStartsWith(x.Name, "a")).Should().Be(BsonDocument.Parse("{ $encStrStartsWith : { input : '$Name', prefix : 'a' } }"));

            // Field: a null serializer falls back to the registered serializer (SerializerFinderVisitMethodCall DeduceFieldMethodSerializers)
            Render(x => Mql.Field<D, int>(x, "X", null) + 1).Should().Be(BsonDocument.Parse("{ $add : ['$X', 1] }"));
            // Constant: a null serializer is not supported
            Record.Exception(() => Render(x => Mql.Constant<int>(1, (IBsonSerializer<int>)null))).Should().BeOfType<ExpressionNotSupportedException>();

            RenderFilter(x => x.Name.StringIn("a", "b")).Should().Be(BsonDocument.Parse("{ Name : { $in : ['a', 'b'] } }"));
            RenderFilter(x => x.Tags.AnyStringIn("a")).Should().Be(BsonDocument.Parse("{ Tags : { $in : ['a'] } }"));
            var filter = Builders<D>.Filter.Eq(d => d.X, 1);
            RenderFilter(x => filter.Inject()).Should().Be(BsonDocument.Parse("{ X : 1 }"));

            // the stubs themselves throw when executed
            Record.Exception(() => "a".StrLenBytes()).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => Mql.EncStrContains(null, "a")).Should().BeOfType<NotSupportedException>();
        }

        // ---- Task 3: sequence and window LINQ stubs ----

        public class W
        {
            public int Id { get; set; }
            public int X { get; set; }
            public string S { get; set; }
            public int[] A { get; set; }
            public List<WItem> Items { get; set; }
        }

        public class WItem
        {
            public int Y { get; set; }
        }

        // the only nullable reference-typed positions of the two Task 3 classes: the optional window of the 133 window
        // functions (the 1j options shape; WindowMethodToAggregationExpressionTranslator.ToAstWindow treats a null window as
        // "no window", which the server reads as the unbounded default)
        private static bool IsWindowParameter(string key) =>
            key.StartsWith("ISetWindowFieldsPartitionExtensions.") && key.EndsWith("(window)");

        [Fact]
        public void Sequence_and_window_stubs_reflection_sweep()
        {
            var types = new[] { typeof(MongoEnumerable), typeof(ISetWindowFieldsPartitionExtensions) };
            var allKeys = new List<string>();
            foreach (var type in types)
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    var arity = method.GetParameters().Length;
                    allKeys.AddRange(method.GetParameters().Select(p => $"{type.Name}.{method.Name}#{arity}({p.Name})"));
                }
            }

            var nullable = allKeys.Where(IsWindowParameter).Distinct().ToArray();
            var failures = new List<string>();
            var visited = SweepStubs(types, nullable, failures);

            failures.Should().BeEmpty();
            // N1 (c): MongoEnumerable mirrors System.Linq.Enumerable, so nothing in it is nullable (directive only)
            visited.Where(k => k.StartsWith("MongoEnumerable.")).Where(nullable.Contains).Should().BeEmpty();
            // exactly the 133 optional windows are nullable (a key can cover several overloads of the same arity)
            visited.Count(nullable.Contains).Should().Be(133);
            visited.Count(k => k.EndsWith("(window)")).Should().Be(133);
            visited.Should().Contain(new[]
            {
                "MongoEnumerable.AllElements#1(source)", "MongoEnumerable.AllMatchingElements#2(identifier)", "MongoEnumerable.Where#3(source)",
                "MongoEnumerable.Where#3(predicate)", "MongoEnumerable.Where#3()", "MongoEnumerable.Median#1(source)", "MongoEnumerable.Percentile#2(percentiles)",
                "MongoEnumerable.Percentile#3(selector)", "MongoEnumerable.Top#3(sortBy)", "MongoEnumerable.TopN#5(n)", "MongoEnumerable.BottomN#4()",
                "ISetWindowFieldsPartitionExtensions.Sum#3(partition)", "ISetWindowFieldsPartitionExtensions.Sum#3(selector)",
                "ISetWindowFieldsPartitionExtensions.ConcatArrays#3(selector)", "ISetWindowFieldsPartitionExtensions.Top#4(sortBy)",
                "ISetWindowFieldsPartitionExtensions.ExponentialMovingAverage#4(weighting)", "ISetWindowFieldsPartitionExtensions.Percentile#4(percentiles)",
                "ISetWindowFieldsPartitionExtensions.Shift#3(partition)", "ISetWindowFieldsPartitionExtensions.Rank#1(partition)",
                "ISetWindowFieldsPartitionExtensions.AddToSet#3()", "ISetWindowFieldsPartitionExtensions.Percentile#4()"
            });

            // every window parameter is the optional SetWindowFieldsWindow window = null (default unchanged)
            var windowParameters = typeof(ISetWindowFieldsPartitionExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetParameters())
                .Where(p => p.Name == "window")
                .ToArray();
            windowParameters.Should().HaveCount(133);
            windowParameters.Should().OnlyContain(p => p.ParameterType == typeof(SetWindowFieldsWindow) && p.HasDefaultValue && p.DefaultValue == null);
            windowParameters.Should().OnlyContain(p => __context.Create(p).ReadState == NullabilityState.Nullable);
            typeof(ISetWindowFieldsPartitionExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Should().HaveCount(138);
            typeof(MongoEnumerable).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Should().HaveCount(98);
        }

        [Fact]
        public void Sequence_and_window_stubs_generic_positions()
        {
            // N2: the caller-chosen generic results and operands stay bare (raw flag 1); no flow attributes; defaults unchanged
            var genericResults = new (Type Type, string Name)[]
            {
                (typeof(ISetWindowFieldsPartitionExtensions), "Shift"), (typeof(ISetWindowFieldsPartitionExtensions), "First"),
                (typeof(ISetWindowFieldsPartitionExtensions), "Last"), (typeof(ISetWindowFieldsPartitionExtensions), "Locf"),
                (typeof(ISetWindowFieldsPartitionExtensions), "Min"), (typeof(ISetWindowFieldsPartitionExtensions), "Max"),
                (typeof(ISetWindowFieldsPartitionExtensions), "Top"), (typeof(ISetWindowFieldsPartitionExtensions), "Bottom"),
                (typeof(MongoEnumerable), "Top"), (typeof(MongoEnumerable), "Bottom"), (typeof(MongoEnumerable), "AllElements"),
                (typeof(MongoEnumerable), "AllMatchingElements"), (typeof(MongoEnumerable), "FirstMatchingElement")
            };
            foreach (var (type, name) in genericResults)
            {
                foreach (var method in Methods(type, name))
                {
                    method.ReturnType.IsGenericParameter.Should().BeTrue($"{type.Name}.{name} returns a type parameter");
                    NullableFlag(method.ReturnParameter, 0).Should().Be(1, $"{type.Name}.{name} result is bare");
                }
            }

            var shiftWithDefault = Methods(typeof(ISetWindowFieldsPartitionExtensions), "Shift").Single(m => m.GetParameters().Length == 4);
            NullableFlag(shiftWithDefault.GetParameters()[3], 0).Should().Be(1, "Shift defaultValue is a bare TValue");
            foreach (var method in typeof(MongoEnumerable).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => m.GetParameters().Any(p => p.Name == "key")))
            {
                NullableFlag(method.GetParameters().Single(p => p.Name == "key"), 0).Should().Be(1, $"{method.Name} key is a bare TKey");
            }

            // the result sequences are non-null with bare elements
            var addToSet = Methods(typeof(ISetWindowFieldsPartitionExtensions), "AddToSet").Single();
            NullableFlag(addToSet.ReturnParameter, 0).Should().Be(1);
            NullableFlag(addToSet.ReturnParameter, 1).Should().Be(1);
            NullableFlag(addToSet.GetParameters()[2], 0).Should().Be(2, "SetWindowFieldsWindow? window = null");

            foreach (var method in new[] { typeof(MongoEnumerable), typeof(ISetWindowFieldsPartitionExtensions) }.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)))
            {
                FlowAttributes(method.ReturnParameter).Should().BeEmpty(method.Name);
                foreach (var parameter in method.GetParameters())
                {
                    FlowAttributes(parameter).Should().BeEmpty($"{method.DeclaringType.Name}.{method.Name}({parameter.Name})");
                    parameter.HasDefaultValue.Should().Be(parameter.Name is "window" or "min" or "max", $"{method.DeclaringType.Name}.{method.Name}({parameter.Name})");
                }
            }

            // the internal ToHashSet is non-null in and out (Ensure guard)
            var toHashSet = typeof(MongoEnumerable).GetMethod("ToHashSet", BindingFlags.NonPublic | BindingFlags.Static);
            AssertParameters(toHashSet);
            Return(toHashSet).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void MongoEnumerable_mirrors_System_Linq_Enumerable()
        {
            // every MongoEnumerable member whose name also exists on System.Linq.Enumerable (Where, and the internal ToHashSet)
            // has the same nullability as the BCL overloads for each parameter name they share, and the same result state
            var compared = 0;
            foreach (var method in typeof(MongoEnumerable).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var twins = typeof(Enumerable).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == method.Name).ToArray();
                if (twins.Length == 0)
                {
                    continue;
                }

                foreach (var parameter in method.GetParameters().Where(p => !p.ParameterType.IsValueType && !p.ParameterType.IsGenericParameter))
                {
                    var twinParameters = twins.SelectMany(t => t.GetParameters()).Where(p => p.Name == parameter.Name).ToArray();
                    twinParameters.Should().NotBeEmpty($"Enumerable.{method.Name} has a parameter {parameter.Name}");
                    foreach (var twinParameter in twinParameters)
                    {
                        __context.Create(parameter).ReadState.Should().Be(__context.Create(twinParameter).ReadState, $"MongoEnumerable.{method.Name}({parameter.Name}) vs Enumerable");
                        compared++;
                    }
                }

                Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"MongoEnumerable.{method.Name} result");
                twins.Where(t => t.ReturnType.IsGenericType && t.ReturnType.GetGenericTypeDefinition() == method.ReturnType.GetGenericTypeDefinition())
                    .Should().OnlyContain(t => Return(t).ReadState == NullabilityState.NotNull, $"Enumerable.{method.Name} result");
            }

            compared.Should().BeGreaterThan(0);
        }

        [Fact]
        public void Sequence_and_window_stubs_behavior()
        {
            var serializationDomain = BsonSerializer.DefaultSerializationDomain;
            var serializer = serializationDomain.SerializerRegistry.GetSerializer<W>();
            BsonValue Render<TResult>(Expression<Func<W, TResult>> expression) =>
                LinqProviderAdapter.TranslateExpressionToAggregateExpression(expression, serializer, serializationDomain, translationOptions: null);
            BsonDocument RenderStage<TWindowFields>(Expression<Func<ISetWindowFieldsPartition<W>, TWindowFields>> output) =>
                PipelineStageDefinitionBuilder.SetWindowFields(output).Render(new RenderArgs<W>(serializer, serializationDomain.SerializerRegistry)).Documents.Single();

            // a null window is "no window" (ToAstWindow returns null), the same as omitting it; Shift takes no window
            RenderStage(p => new { S = p.Sum(x => x.X, null), M = p.Shift(x => x.S, -1) })
                .Should().Be(BsonDocument.Parse("{ $setWindowFields : { output : { S : { $sum : '$X' }, M : { $shift : { output : '$S', by : -1 } } } } }"));
            RenderStage(p => new { S = p.Sum(x => x.X, DocumentsWindow.Create(-1, 1)) })
                .Should().Be(BsonDocument.Parse("{ $setWindowFields : { output : { S : { $sum : '$X', window : { documents : [-1, 1] } } } } }"));
            RenderStage(p => new { E = p.ExponentialMovingAverage(x => x.X, ExponentialMovingAverageWeighting.N(3), null) })
                .Should().Be(BsonDocument.Parse("{ $setWindowFields : { output : { E : { $expMovingAvg : { input : '$X', N : 3 } } } } }"));
            RenderStage(p => new { T = p.Top(Builders<W>.Sort.Ascending(x => x.X), x => x.S, null) })
                .Should().Be(BsonDocument.Parse("{ $setWindowFields : { output : { T : { $top : { sortBy : { X : 1 }, output : '$S' } } } } }"));
            // a null weighting or sortBy constant is not supported: the AST guards the weighting, and the reflected sortBy render dereferences it
            Record.Exception(() => RenderStage(p => new { E = p.ExponentialMovingAverage(x => x.X, (ExponentialMovingAverageWeighting)null, null) })).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("weighting");
            Record.Exception(() => RenderStage(p => new { T = p.Top((SortDefinition<W>)null, x => x.S, null) })).Should().BeOfType<TargetInvocationException>().Which.InnerException.Should().BeOfType<NullReferenceException>();

            // the MongoEnumerable stubs
            Render(x => x.A.Median()).Should().Be(BsonDocument.Parse("{ $median : { input : '$A', method : 'approximate' } }"));
            Render(x => x.A.Percentile(new[] { 0.5 })).Should().Be(BsonDocument.Parse("{ $percentile : { input : '$A', p : [0.5], method : 'approximate' } }"));
            // a null percentiles constant is not omitted (it renders p : null), so percentiles stays non-null, as in the BCL shapes
            Render(x => x.A.Percentile((IEnumerable<double>)null)).Should().Be(BsonDocument.Parse("{ $percentile : { input : '$A', p : null, method : 'approximate' } }"));
            Render(x => x.A.Where(i => i > 1, 2)).Should().Be(BsonDocument.Parse("{ $filter : { input : '$A', as : 'i', cond : { $gt : ['$$i', 1] }, limit : 2 } }"));

            // AllMatchingElements renders "$[identifier]"; a null identifier happens to render "$[]" (the AllElements operator; pre-existing, not a contract)
            var updateArgs = new RenderArgs<W>(serializer, serializationDomain.SerializerRegistry);
            Builders<W>.Update.Set(x => x.Items.AllMatchingElements("i").Y, 1).Render(updateArgs).Should().Be(BsonDocument.Parse("{ $set : { 'Items.$[i].Y' : 1 } }"));
            Builders<W>.Update.Set(x => x.Items.AllElements().Y, 1).Render(updateArgs).Should().Be(BsonDocument.Parse("{ $set : { 'Items.$[].Y' : 1 } }"));
            Builders<W>.Update.Set(x => x.Items.AllMatchingElements(null).Y, 1).Render(updateArgs).Should().Be(BsonDocument.Parse("{ $set : { 'Items.$[].Y' : 1 } }"));

            // the stubs themselves throw when executed
            Record.Exception(() => new[] { 1 }.Median()).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => new[] { 1 }.Where(i => i > 0, 1)).Should().BeOfType<NotSupportedException>();
            Record.Exception(() => ((ISetWindowFieldsPartition<W>)null).Count()).Should().BeOfType<InvalidOperationException>();
        }

        // ---- Task 4: MongoQueryable ----

        public class Q
        {
            public int Id { get; set; }
            public int K { get; set; }
            public string Name { get; set; }
            public DateTime Date { get; set; }
            public float[] Emb { get; set; }
        }

        // the only nullable reference-typed positions of MongoQueryable, keyed "MongoQueryable.Method#arity(parameter)" (a key
        // covers every overload of that arity): the optional serializers (row 70 shape), the Densify partitionByFields shells
        // (the 1k stage mirror, row 130), the Search/SearchMeta/VectorSearch options (the 1k/1m stage mirror)
        private static readonly string[] __mongoQueryableNullable =
        {
            "MongoQueryable.AppendStage#3(resultSerializer)", "MongoQueryable.As#2(resultSerializer)",
            "MongoQueryable.Densify#4(partitionByFields)",
            "MongoQueryable.Search#7(highlight)", "MongoQueryable.Search#7(indexName)", "MongoQueryable.Search#7(count)", "MongoQueryable.Search#3(searchOptions)",
            "MongoQueryable.SearchMeta#4(indexName)", "MongoQueryable.SearchMeta#4(count)",
            "MongoQueryable.VectorSearch#5(options)"
        };

        private static MethodInfo[] MongoQueryableMethods() =>
            typeof(MongoQueryable).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);

        [Fact]
        public void MongoQueryable_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepStubs(new[] { typeof(MongoQueryable) }, __mongoQueryableNullable, failures);

            // U1: the 4 Densify selector results are object? (field x2, the partitionByFields elements x2); nothing else nested is nullable
            failures.Should().BeEquivalentTo(new[]
            {
                "MongoQueryable.Densify#4(field) nested Object is Nullable", "MongoQueryable.Densify#4(field) nested Object is Nullable",
                "MongoQueryable.Densify#4(partitionByFields) nested Object is Nullable", "MongoQueryable.Densify#4(partitionByFields) nested Object is Nullable"
            });
            visited.Should().Contain(__mongoQueryableNullable, "every allow-listed position exists");
            // Densify and VectorSearch keys cover 2 overloads each
            visited.Count(__mongoQueryableNullable.Contains).Should().Be(12);
            visited.Should().Contain(new[]
            {
                "MongoQueryable.AnyAsync#2(source)", "MongoQueryable.AppendStage#3(stage)", "MongoQueryable.Densify#4(range)",
                "MongoQueryable.Documents#2(documents)", "MongoQueryable.Documents#3(documentSerializer)", "MongoQueryable.FirstOrDefaultAsync#2()",
                "MongoQueryable.GroupJoin#5(inner)", "MongoQueryable.GroupJoin#5(resultSelector)", "MongoQueryable.Join#5(inner)", "MongoQueryable.LeftJoin#5(inner)",
                "MongoQueryable.LeftJoin#5(resultSelector)", "MongoQueryable.Lookup#4(from)", "MongoQueryable.Lookup#4(documents)", "MongoQueryable.Lookup#3(pipeline)",
                "MongoQueryable.Lookup#5()", "MongoQueryable.Search#7(searchDefinition)", "MongoQueryable.SearchMeta#4()", "MongoQueryable.Skip#2(source)",
                "MongoQueryable.ToAsyncEnumerable#1()", "MongoQueryable.ToCursor#2()", "MongoQueryable.ToCursorAsync#2()", "MongoQueryable.ToListAsync#2()",
                "MongoQueryable.VectorSearch#5(field)", "MongoQueryable.VectorSearch#5(queryVector)"
            });
            // 165 methods; 416 reference-typed positions (results and parameters; value types and bare type parameters are skipped)
            MongoQueryableMethods().Should().HaveCount(165);
            visited.Should().HaveCount(416);
        }

        [Fact]
        public void MongoQueryable_generic_positions()
        {
            // N3: the *OrDefault terminals return Task<TSource?> (the 1e *OrDefault rule), and MaxAsync/MinAsync return
            // Task<TSource?>/Task<TResult?> (the BCL Queryable.Max/Min shape): $group $max/$min over values that are all null or
            // missing yields null (only an empty source throws, in SingleFinalizer); FirstAsync/SingleAsync stay bare
            foreach (var method in MongoQueryableMethods().Where(m => m.Name is "FirstOrDefaultAsync" or "SingleOrDefaultAsync" or "MaxAsync" or "MinAsync"))
            {
                method.ReturnType.GetGenericArguments()[0].IsGenericParameter.Should().BeTrue();
                NullableFlag(method.ReturnParameter, 0).Should().Be(1, $"{method.Name} Task");
                NullableFlag(method.ReturnParameter, 1).Should().Be(2, $"{method.Name} result is TSource?/TResult?");
            }

            MongoQueryableMethods().Count(m => m.Name is "FirstOrDefaultAsync" or "SingleOrDefaultAsync").Should().Be(4);
            MongoQueryableMethods().Count(m => m.Name is "MaxAsync" or "MinAsync").Should().Be(4);
            foreach (var method in MongoQueryableMethods().Where(m => m.Name is "FirstAsync" or "SingleAsync"))
            {
                method.ReturnType.GetGenericArguments()[0].IsGenericParameter.Should().BeTrue();
                NullableFlag(method.ReturnParameter, 1).Should().Be(1, $"{method.Name} result is bare");
            }

            // N4: LeftJoin's result selector takes TInner? (the .NET 10 Queryable.LeftJoin shape); Expression<Func<TOuter, TInner?, TResult>>
            var leftJoin = MongoQueryableMethods().Single(m => m.Name == "LeftJoin");
            var resultSelector = leftJoin.GetParameters().Single(p => p.Name == "resultSelector");
            NullableFlag(resultSelector, 0).Should().Be(1);
            NullableFlag(resultSelector, 1).Should().Be(1);
            NullableFlag(resultSelector, 2).Should().Be(1, "TOuter is bare");
            NullableFlag(resultSelector, 3).Should().Be(2, "TInner? (default when no inner element matches)");
            NullableFlag(resultSelector, 4).Should().Be(1, "TResult is bare");
            Param(leftJoin, "inner").ReadState.Should().Be(NullabilityState.NotNull);

            // U1: the Densify selector results are object?, and the partitionByFields shells are nullable with non-null elements
            var densifies = MongoQueryableMethods().Where(m => m.Name == "Densify").ToArray();
            densifies.Should().HaveCount(2);
            foreach (var densify in densifies)
            {
                Param(densify, "field").GenericTypeArguments[0].GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable, "object? field selector");
                var partitionByFields = Param(densify, "partitionByFields");
                partitionByFields.ReadState.Should().Be(NullabilityState.Nullable);
                var element = partitionByFields.ElementType ?? partitionByFields.GenericTypeArguments[0];
                element.ReadState.Should().Be(NullabilityState.NotNull);
                element.GenericTypeArguments[0].GenericTypeArguments[1].ReadState.Should().Be(NullabilityState.Nullable, "object? partition selector");
                Param(densify, "range").ReadState.Should().Be(NullabilityState.NotNull);
            }

            // the optional serializers are IBsonSerializer<TResult>? with a bare TResult (row 70)
            foreach (var name in new[] { "AppendStage", "As" })
            {
                var resultSerializer = Methods(typeof(MongoQueryable), name).Single().GetParameters().Single(p => p.Name == "resultSerializer");
                NullableFlag(resultSerializer, 0).Should().Be(2, $"{name} resultSerializer");
                NullableFlag(resultSerializer, 1).Should().Be(1, $"{name} resultSerializer type argument is bare");
            }

            // no flow attributes; the defaults are unchanged
            foreach (var method in MongoQueryableMethods())
            {
                FlowAttributes(method.ReturnParameter).Should().BeEmpty(method.Name);
                foreach (var parameter in method.GetParameters())
                {
                    FlowAttributes(parameter).Should().BeEmpty($"{method.Name}({parameter.Name})");
                    var expectedDefault =
                        parameter.Name == "cancellationToken" ||
                        (method.Name is "AppendStage" or "As" && parameter.Name == "resultSerializer") ||
                        (method.Name == "Densify" && parameter.Name == "partitionByFields" && !parameter.ParameterType.IsArray) ||
                        (method.Name == "Search" && parameter.Name is "highlight" or "indexName" or "count" or "returnStoredSource" or "scoreDetails") ||
                        (method.Name == "SearchMeta" && parameter.Name is "indexName" or "count") ||
                        (method.Name == "VectorSearch" && parameter.Name == "options");
                    parameter.HasDefaultValue.Should().Be(expectedDefault, $"{method.Name}({parameter.Name})");
                }
            }

            // the private cursor-source helper is non-null in and out (it throws otherwise)
            var getCursorSource = typeof(MongoQueryable).GetMethod("GetCursorSource", BindingFlags.NonPublic | BindingFlags.Static);
            AssertParameters(getCursorSource);
            Return(getCursorSource).ReadState.Should().Be(NullabilityState.NotNull);
        }

        // a parameter's type with type parameters erased (TSource and TInput compare equal)
        private static string Shape(Type type) =>
            type.IsGenericParameter ? "T" :
            type.IsArray ? Shape(type.GetElementType()) + "[]" :
            type.IsGenericType ? type.GetGenericTypeDefinition().Name + "<" + string.Join(",", type.GetGenericArguments().Select(Shape)) + ">" :
            type.Name;

        // the read states of every position that is not a bare type parameter, depth first
        private static IEnumerable<NullabilityState> PositionStates(NullabilityInfo info) =>
            (info.Type.IsGenericParameter ? Array.Empty<NullabilityState>() : new[] { info.ReadState })
                .Concat((info.ElementType != null ? new[] { info.ElementType } : Array.Empty<NullabilityInfo>()).Concat(info.GenericTypeArguments).SelectMany(PositionStates));

        [Fact]
        public void MongoQueryable_stage_mirrors_match_PipelineStageDefinitionBuilder()
        {
            // Search, SearchMeta, VectorSearch and Densify mirror the annotated stage builder, parameter by parameter (by name and shape)
            var compared = 0;
            foreach (var method in MongoQueryableMethods().Where(m => m.Name is "Search" or "SearchMeta" or "VectorSearch" or "Densify"))
            {
                var parameters = method.GetParameters().Skip(1).ToArray();
                var twin = typeof(PipelineStageDefinitionBuilder).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Where(m => m.Name == method.Name)
                    .Single(m => m.GetParameters().Select(p => p.Name + ":" + Shape(p.ParameterType)).SequenceEqual(parameters.Select(p => p.Name + ":" + Shape(p.ParameterType))));
                foreach (var (parameter, twinParameter) in parameters.Zip(twin.GetParameters()))
                {
                    PositionStates(__context.Create(parameter)).Should().Equal(PositionStates(__context.Create(twinParameter)), $"MongoQueryable.{method.Name}({parameter.Name}) vs PipelineStageDefinitionBuilder");
                    compared++;
                }
            }

            // Search x2 (6 + 2 parameters), SearchMeta (3), VectorSearch x2 (4 + 4), Densify x2 (3 + 3)
            compared.Should().Be(8 + 3 + 8 + 6);
        }

        // a Moq collection that also implements the internal non-generic IMongoCollection the Lookup and LeftJoin translators read
        private static IMongoCollection<TDocument> CreateForeignCollection<TDocument>(IMongoClient client, string name)
        {
            var mock = new Mock<IMongoCollection<TDocument>>();
            var collectionNamespace = new CollectionNamespace("d", name);
            var documentSerializer = BsonSerializer.LookupSerializer<TDocument>();
            mock.As<IMongoCollection>().SetupGet(c => c.CollectionNamespace).Returns(collectionNamespace);
            mock.As<IMongoCollection>().SetupGet(c => c.DocumentSerializer).Returns(documentSerializer);
            mock.SetupGet(c => c.Database).Returns(CreateDatabase(client));
            mock.SetupGet(c => c.Settings).Returns(new MongoCollectionSettings());
            mock.SetupGet(c => c.CollectionNamespace).Returns(collectionNamespace);
            mock.SetupGet(c => c.DocumentSerializer).Returns(documentSerializer);
            return mock.Object;
        }

        [Fact]
        public void MongoQueryable_behavior()
        {
            // the client needs settings for the translation options that ToString() reads
            var client = CreateClient();
            Mock.Get(client).SetupGet(c => c.Settings).Returns(new MongoClientSettings());
            var collection = CreateCollection<Q>(client);
            var queryable = collection.AsQueryable();

            // a Densify without partition fields omits partitionByFields (the null array renders no partitionByFields)
            var range = DensifyRange.DateTime(DensifyBounds.Full, 1, DensifyDateTimeUnit.Hours);
            queryable.Densify(x => x.Date, range).ToString()
                .Should().Be("d.c.Aggregate([{ \"$densify\" : { \"field\" : \"Date\", \"range\" : { \"step\" : 1, \"unit\" : \"hour\", \"bounds\" : \"full\" } } }])");
            queryable.Densify(x => x.Date, range, partitionByFields: (IEnumerable<Expression<Func<Q, object>>>)null).ToString()
                .Should().Be(queryable.Densify(x => x.Date, range).ToString());
            queryable.Densify(x => x.Date, range, x => x.Name).ToString()
                .Should().Be("d.c.Aggregate([{ \"$densify\" : { \"field\" : \"Date\", \"partitionByFields\" : [\"Name\"], \"range\" : { \"step\" : 1, \"unit\" : \"hour\", \"bounds\" : \"full\" } } }])");

            // the Search options are omitted when null
            var searchDefinition = Builders<Q>.Search.Text(x => x.Name, "a");
            queryable.Search(searchDefinition, highlight: null, indexName: null).ToString()
                .Should().Be("d.c.Aggregate([{ \"$search\" : { \"text\" : { \"query\" : \"a\", \"path\" : \"Name\" } } }])");
            queryable.Search(searchDefinition, (SearchOptions<Q>)null).ToString().Should().Be(queryable.Search(searchDefinition).ToString());
            queryable.SearchMeta(searchDefinition).ToString()
                .Should().Be("d.c.Aggregate([{ \"$searchMeta\" : { \"text\" : { \"query\" : \"a\", \"path\" : \"Name\" } } }])");

            // VectorSearch without options renders no filter
            queryable.VectorSearch(x => x.Emb, new[] { 1.0f }, 10).ToString()
                .Should().Be("d.c.Aggregate([{ \"$vectorSearch\" : { \"path\" : \"Emb\", \"limit\" : 10, \"numCandidates\" : 100, \"index\" : \"default\", \"queryVector\" : [1.0] } }])");

            // AppendStage and As with a null result serializer fall back to the stage's or the registered serializer
            PipelineStageDefinition<Q, BsonDocument> stage = "{ $match : { K : 1 } }";
            queryable.AppendStage<Q, BsonDocument>(stage, null).ToString().Should().Be("d.c.Aggregate([{ \"$match\" : { \"K\" : 1 } }])");
            queryable.As<Q, BsonDocument>(null).Select(d => d["K"]).ToString().Should().Be("d.c.Aggregate([{ \"$project\" : { \"_v\" : \"$K\", \"_id\" : 0 } }])");

            // LeftJoin: the inner element of an unmatched outer element is null ($unwind with preserveNullAndEmptyArrays)
            queryable.LeftJoin(CreateForeignCollection<Q>(client, "f").AsQueryable(), o => o.K, i => i.K, (o, i) => new { o.Name, Inner = i }).ToString()
                .Should().Be("d.c.Aggregate([{ \"$project\" : { \"_outer\" : \"$$ROOT\", \"_id\" : 0 } }, { \"$lookup\" : { \"from\" : \"f\", \"localField\" : \"_outer.K\", \"foreignField\" : \"K\", \"as\" : \"_inner\" } }, "
                    + "{ \"$unwind\" : { \"path\" : \"$_inner\", \"preserveNullAndEmptyArrays\" : true } }, { \"$project\" : { \"Name\" : \"$_outer.Name\", \"Inner\" : \"$_inner\", \"_id\" : 0 } }])");

            // Lookup's Results are always an array ($lookup emits [] for no match), so r.Results.Length renders $size
            queryable.Lookup(CreateForeignCollection<Q>(client, "f"), x => x.K, y => y.K).Select(r => r.Results.Length).ToString()
                .Should().Be("d.c.Aggregate([{ \"$project\" : { \"_local\" : \"$$ROOT\", \"_id\" : 0 } }, { \"$lookup\" : { \"from\" : \"f\", \"localField\" : \"_local.K\", \"foreignField\" : \"K\", \"as\" : \"_results\" } }, "
                    + "{ \"$project\" : { \"_v\" : { \"$size\" : \"$_results\" }, \"_id\" : 0 } }])");

            // the cursor and provider helpers require a MongoDB queryable (both throw synchronously, before any Task is created)
            var notMongo = new Q[0].AsQueryable();
            Record.Exception(() => notMongo.ToCursor()).Should().BeOfType<ArgumentException>().Subject.ParamName.Should().Be("source");
            Record.Exception(() => notMongo.ToAsyncEnumerable()).Should().BeOfType<ArgumentException>().Subject.ParamName.Should().Be("source");
            Record.Exception(() => { _ = notMongo.FirstOrDefaultAsync(); }).Should().BeOfType<ArgumentException>().Subject.ParamName.Should().Be("source");
            Record.Exception(() => { _ = ((IQueryable<Q>)null).FirstOrDefaultAsync(); }).Should().BeOfType<ArgumentNullException>().Subject.ParamName.Should().Be("source");
            Record.Exception(() => queryable.Densify(x => x.Date, null)).Should().BeOfType<ArgumentNullException>().Subject.ParamName.Should().Be("range");
            Record.Exception(() => queryable.Search((SearchDefinition<Q>)null)).Should().BeOfType<ArgumentNullException>().Subject.ParamName.Should().Be("searchDefinition");
        }
    }
}
#endif
