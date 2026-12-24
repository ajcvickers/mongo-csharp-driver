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
using System.Net.Security;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Encryption;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests.Encryption
{
    // Contract tests for the nullable rollout of the MongoDB.Driver.Encryption project (Pass 1o): annotations that encode
    // a deliberate decision must be visible to consumers through reflection. These tests never connect to a server, never
    // contact a KMS and register nothing globally.
    public class NullableEncryptionProjectContractTests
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

        private static bool IsOptional(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Optional<>);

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

        // A reference position is checked directly. An Optional<X> position (a struct) is checked through its type argument X
        // under the same key, so the allow-list names the O3 Optional<X?> parameters like any other nullable position;
        // Optional<value type> positions are skipped.
        private static void CheckPosition(NullabilityInfo info, string key, ICollection<string> visited, ICollection<string> failures, string[] nullable, bool checkWriteState = false)
        {
            if (IsOptional(info.Type))
            {
                info = info.GenericTypeArguments[0];
            }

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

        // every reference-typed position (and Optional<reference type> argument) of the public and protected members declared
        // by the types (properties, fields, method and constructor parameters and results), keyed "Type.Property",
        // "Type.Method(parameter)", "Type.Method()" (return)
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

        private static readonly CollectionNamespace __keyVaultNamespace = CollectionNamespace.FromFullName("db.coll");

        private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> CreateLocalKmsProviders() =>
            new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                { "local", new Dictionary<string, object> { { "key", new byte[96] } } }
            };

        // ---- Task 1: public options, results, exceptions and ClientEncryptionOptions ----

        // every public type declared in the 12 Task 1 files (EncryptionOptionsExtensions is internal)
        private static readonly Type[] __task1Types =
        {
            typeof(EncryptionAlgorithm), typeof(RangeOptions), typeof(PrefixOptions), typeof(SubstringOptions), typeof(SuffixOptions),
            typeof(StringOptions), typeof(EncryptOptions), typeof(DataKeyOptions), typeof(RewrapManyDataKeyOptions),
            typeof(RewrapManyDataKeyResult), typeof(CreateEncryptedCollectionResult), typeof(CryptException), typeof(LibraryLoadingException),
            typeof(MongoEncryptionException), typeof(MongoEncryptionCreateCollectionException), typeof(ClientEncryptionOptions)
        };

        // the only nullable positions: the unset-able options (O3: Optional<X?> parameters and their nullable getters), the
        // result of a rewrap that matched no key, the encrypted fields of a failed create (null when the options had none) and
        // the exception message (the 1e exception rule)
        private static readonly string[] __task1Nullable =
        {
            "ClientEncryptionOptions..ctor(kmsConnector)", "ClientEncryptionOptions.With(kmsConnector)", "ClientEncryptionOptions.KmsConnector",
            "EncryptOptions..ctor(alternateKeyName)", "EncryptOptions..ctor(queryType)", "EncryptOptions..ctor(rangeOptions)",
            "EncryptOptions.With(alternateKeyName)", "EncryptOptions.With(queryType)", "EncryptOptions.With(rangeOptions)",
            "EncryptOptions.AlternateKeyName", "EncryptOptions.QueryType", "EncryptOptions.RangeOptions", "EncryptOptions.StringOptions",
            "RangeOptions..ctor(min)", "RangeOptions..ctor(max)", "RangeOptions.Min", "RangeOptions.Max",
            "StringOptions..ctor(prefixOptions)", "StringOptions..ctor(substringOptions)", "StringOptions..ctor(suffixOptions)",
            "StringOptions.PrefixOptions", "StringOptions.SubstringOptions", "StringOptions.SuffixOptions",
            "DataKeyOptions..ctor(alternateKeyNames)", "DataKeyOptions..ctor(masterKey)", "DataKeyOptions..ctor(keyMaterial)",
            "DataKeyOptions.With(alternateKeyNames)", "DataKeyOptions.With(masterKey)", "DataKeyOptions.With(keyMaterial)",
            "DataKeyOptions.AlternateKeyNames", "DataKeyOptions.KeyMaterial", "DataKeyOptions.MasterKey",
            "RewrapManyDataKeyOptions..ctor(masterKey)", "RewrapManyDataKeyOptions.With(masterKey)", "RewrapManyDataKeyOptions.MasterKey",
            "RewrapManyDataKeyResult.BulkWriteResult",
            "MongoEncryptionCreateCollectionException..ctor(encryptedFields)", "MongoEncryptionCreateCollectionException.EncryptedFields",
            "LibraryLoadingException..ctor(message)"
        };

        [Fact]
        public void Task1_public_types_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = Sweep(__task1Types, __task1Nullable, failures);

            failures.Should().BeEmpty();
            __task1Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Count(key => __task1Nullable.Contains(key)).Should().Be(48); // overloads repeat keys (EncryptOptions: 4 constructors, 2 With)
            visited.Should().HaveCount(81); // every reference (or Optional<reference>) position of the 16 public types
        }

        [Fact]
        public void Task1_Optional_reference_option_counts()
        {
            // O3: the Optional<X?> positions per member (public constructors, the private ClientEncryptionOptions constructor, With)
            static int Count(MethodBase method) =>
                method.GetParameters().Count(p => IsOptional(p.ParameterType) && !p.ParameterType.GetGenericArguments()[0].IsValueType
                    && __context.Create(p).GenericTypeArguments[0].ReadState == NullabilityState.Nullable);

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            var counts = new[] { typeof(ClientEncryptionOptions), typeof(EncryptOptions), typeof(RangeOptions), typeof(StringOptions), typeof(DataKeyOptions), typeof(RewrapManyDataKeyOptions) }
                .ToDictionary(t => t.Name, t => t.GetConstructors(flags).Cast<MethodBase>().Concat(t.GetMethods(flags).Where(m => m.Name == "With")).Sum(Count));

            counts.Should().Equal(new Dictionary<string, int>
            {
                { "ClientEncryptionOptions", 3 }, { "EncryptOptions", 15 }, { "RangeOptions", 2 }, { "StringOptions", 3 }, { "DataKeyOptions", 6 }, { "RewrapManyDataKeyOptions", 2 }
            });

            // the non-null Optional<X> reference options: guarded (keyVaultClient, keyVaultNamespace, kmsProviders, algorithm, provider) or R1 (tlsOptions)
            var with = Methods(typeof(ClientEncryptionOptions), "With").Single();
            foreach (var name in new[] { "keyVaultClient", "keyVaultNamespace", "kmsProviders", "tlsOptions" })
            {
                GenericArgumentStates(Param(with, name)).Should().OnlyContain(s => s == NullabilityState.NotNull, $"With({name})");
            }

            GenericArgumentStates(Param(Methods(typeof(RewrapManyDataKeyOptions), "With").Single(), "provider")).Should().Equal(NullabilityState.NotNull);
            foreach (var method in Methods(typeof(EncryptOptions), "With"))
            {
                GenericArgumentStates(Param(method, "algorithm")).Should().Equal(NullabilityState.NotNull);
            }

            // DataKeyOptions.alternateKeyNames: the list is optional, its names are not (a null name throws when the key is created)
            GenericArgumentStates(Param(typeof(DataKeyOptions).GetConstructors().Single(), "alternateKeyNames"))
                .Should().Equal(NullabilityState.Nullable, NullabilityState.NotNull);
        }

        [Fact]
        public void Task1_non_public_members()
        {
            var cryptExceptionConstructor = typeof(CryptException).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            AssertParameters(cryptExceptionConstructor, "message");

            var privateConstructor = typeof(ClientEncryptionOptions).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            AssertParameters(privateConstructor);
            GenericArgumentStates(Param(privateConstructor, "kmsConnector")).Should().Equal(NullabilityState.Nullable);
            GenericArgumentStates(Param(privateConstructor, "tlsOptions")).Should().OnlyContain(s => s == NullabilityState.NotNull);

            // R1: the TLS check keeps its early return for a stored explicit null, but the annotation stays non-null
            var tlsCheck = Method(typeof(ClientEncryptionOptions), "EnsureKmsProvidersTlsSettingsAreValid", typeof(IReadOnlyDictionary<string, SslSettings>));
            AssertParameters(tlsCheck);
            var kmsCheck = Method(typeof(ClientEncryptionOptions), "EnsureKmsProvidersAreValid", typeof(IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>>));
            AssertParameters(kmsCheck);
            GenericArgumentStates(Param(kmsCheck, 0)).Should().OnlyContain(s => s == NullabilityState.NotNull);

            Field(typeof(ClientEncryptionOptions), "_kmsConnector").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(ClientEncryptionOptions), "_tlsOptions").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(MongoEncryptionCreateCollectionException), "_encryptedFields").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(CreateEncryptedCollectionResult), "_encryptedFields").ReadState.Should().Be(NullabilityState.NotNull);

            var formatErrorMessage = Method(typeof(MongoEncryptionException), "FormatErrorMessage", typeof(string));
            AssertParameters(formatErrorMessage);
            Return(formatErrorMessage).ReadState.Should().Be(NullabilityState.NotNull);

            var extensions = typeof(ClientEncryption).Assembly.GetType("MongoDB.Driver.Encryption.EncryptionOptionsExtensions");
            foreach (var method in Methods(extensions, "CreateDocument"))
            {
                AssertParameters(method);
                Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            }
        }

        [Fact]
        public void ClientEncryptionOptions_defaults_and_guards()
        {
            var client = Mock.Of<IMongoClient>();
            var subject = new ClientEncryptionOptions(client, __keyVaultNamespace, CreateLocalKmsProviders());

            subject.KmsConnector.Should().BeNull();
            subject.TlsOptions.Should().BeEmpty();
            subject.KeyExpiration.HasValue.Should().BeFalse();
            subject.KeyVaultClient.Should().BeSameAs(client);

            var connector = Mock.Of<IKmsConnector>();
            var withConnector = subject.With(kmsConnector: Optional.Create(connector));
            withConnector.KmsConnector.Should().BeSameAs(connector);
            withConnector.With(kmsConnector: Optional.Create<IKmsConnector>(null)).KmsConnector.Should().BeNull();
            subject.With(kmsConnector: Optional.Create<IKmsConnector>(null)).KmsConnector.Should().BeNull();

            var exception = Record.Exception(() => new ClientEncryptionOptions(null, __keyVaultNamespace, CreateLocalKmsProviders()));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("keyVaultClient");
            exception = Record.Exception(() => subject.With(keyVaultClient: Optional.Create<IMongoClient>(null)));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("keyVaultClient");

            var insecure = new Dictionary<string, SslSettings>
            {
                { "local", new SslSettings { ServerCertificateValidationCallback = new RemoteCertificateValidationCallback((a, b, c, d) => true) } }
            };
            exception = Record.Exception(() => new ClientEncryptionOptions(client, __keyVaultNamespace, CreateLocalKmsProviders(), tlsOptions: insecure));
            exception.Should().BeOfType<ArgumentException>().Which.Message.Should().Be("Insecure TLS options prohibited.");
        }

        [Fact]
        public void ClientEncryptionOptions_explicit_null_tlsOptions_is_stored_and_rejected_by_ClientEncryption()
        {
            // R1: an explicit null is stored (the TLS check returns early) and the controller's guard rejects it when the
            // ClientEncryption is created (local KMS provider: no network)
            var subject = new ClientEncryptionOptions(Mock.Of<IMongoClient>(), __keyVaultNamespace, CreateLocalKmsProviders(), tlsOptions: Optional.Create<IReadOnlyDictionary<string, SslSettings>>(null));
            subject.TlsOptions.Should().BeNull();

            var exception = Record.Exception(() => new ClientEncryption(subject));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("tlsOptions");
        }

        [Fact]
        public void EncryptOptions_RangeOptions_StringOptions_defaults()
        {
            var subject = new EncryptOptions("Indexed", keyId: Guid.NewGuid(), contentionFactor: 0);
            subject.AlternateKeyName.Should().BeNull();
            subject.QueryType.Should().BeNull();
            subject.RangeOptions.Should().BeNull();
            subject.StringOptions.Should().BeNull();
            subject.Algorithm.Should().Be("Indexed");

            Record.Exception(() => new EncryptOptions(algorithm: (string)null, keyId: Guid.NewGuid())).Should().BeOfType<ArgumentNullException>();
            Record.Exception(() => new EncryptOptions("String", stringOptions: null, keyId: Guid.NewGuid())).Should().BeOfType<ArgumentNullException>();

            var rangeOptions = new RangeOptions();
            rangeOptions.Min.Should().BeNull();
            rangeOptions.Max.Should().BeNull();
            rangeOptions.CreateDocument().Should().Be(new BsonDocument());
            new RangeOptions(min: new BsonInt32(0), max: new BsonInt32(200), precision: 2).CreateDocument().Should().Be(BsonDocument.Parse("{ min : 0, max : 200, precision : 2 }"));

            var stringOptions = new StringOptions(true, false);
            stringOptions.PrefixOptions.Should().BeNull();
            stringOptions.SubstringOptions.Should().BeNull();
            stringOptions.SuffixOptions.Should().BeNull();
            stringOptions.CreateDocument().Should().Be(BsonDocument.Parse("{ caseSensitive : true, diacriticSensitive : false }"));
            new StringOptions(false, true, prefixOptions: new PrefixOptions(10, 2), suffixOptions: new SuffixOptions(8, 3)).CreateDocument()
                .Should().Be(BsonDocument.Parse("{ caseSensitive : false, diacriticSensitive : true, prefix : { strMaxQueryLength : 10, strMinQueryLength : 2 }, suffix : { strMaxQueryLength : 8, strMinQueryLength : 3 } }"));
        }

        [Fact]
        public void DataKeyOptions_RewrapManyDataKeyOptions_and_results_defaults()
        {
            var dataKeyOptions = new DataKeyOptions();
            dataKeyOptions.MasterKey.Should().BeNull();
            dataKeyOptions.AlternateKeyNames.Should().BeNull();
            dataKeyOptions.KeyMaterial.Should().BeNull();
            dataKeyOptions.With(masterKey: new BsonDocument("k", 1)).With(masterKey: Optional.Create<BsonDocument>(null)).MasterKey.Should().BeNull();

            var rewrapOptions = new RewrapManyDataKeyOptions("local");
            rewrapOptions.MasterKey.Should().BeNull();
            rewrapOptions.Provider.Should().Be("local");
            Record.Exception(() => new RewrapManyDataKeyOptions(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("provider");

            new RewrapManyDataKeyResult().BulkWriteResult.Should().BeNull();
            new CreateEncryptedCollectionResult(new BsonDocument("fields", new BsonArray())).EncryptedFields.Should().NotBeNull();
        }

        [Fact]
        public void Exceptions_null_tolerance()
        {
            var createCollectionException = new MongoEncryptionCreateCollectionException(new Exception("x"), null);
            createCollectionException.EncryptedFields.Should().BeNull();
            createCollectionException.Message.Should().Be("Encryption related exception: x.");
            createCollectionException.InnerException.Message.Should().Be("x");

            // the inner exception is dereferenced (its Message is formatted), so it is non-null
            Record.Exception(() => new MongoEncryptionException(null)).Should().BeOfType<NullReferenceException>();

            new LibraryLoadingException(null).Message.Should().NotBeNull();
            new CryptException(Library.StatusType.MONGOCRYPT_STATUS_ERROR_CLIENT, 1, null).Message.Should().NotBeNull();
        }

        // ---- Task 2: libmongocrypt P/Invoke layer, safe handles and crypto callbacks ----

        // every reference-typed position (and Optional<reference type> argument) of ALL the members declared by the types,
        // public or not (properties, fields, method and constructor parameters and results; compiler-generated members are
        // skipped; for delegate types only Invoke), keyed like Sweep
        private static List<string> SweepAll(IEnumerable<Type> types, string[] nullable, ICollection<string> failures)
        {
            var visited = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static bool IsGenerated(MemberInfo m) => m.Name.StartsWith("<") || m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false);
            static bool IsValueByRef(ParameterInfo p) => p.ParameterType.IsByRef && p.ParameterType.GetElementType().IsValueType; // ref uint, out uint, ref IntPtr
            foreach (var type in types)
            {
                if (typeof(Delegate).IsAssignableFrom(type))
                {
                    var invoke = type.GetMethod("Invoke");
                    if (invoke.ReturnType != typeof(void))
                    {
                        CheckPosition(__context.Create(invoke.ReturnParameter), $"{type.Name}.Invoke()", visited, failures, nullable);
                    }

                    foreach (var parameter in invoke.GetParameters().Where(p => !IsValueByRef(p)))
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.Invoke({parameter.Name})", visited, failures, nullable);
                    }

                    continue;
                }

                foreach (var property in type.GetProperties(flags).Where(p => !IsGenerated(p)))
                {
                    CheckPosition(__context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable, checkWriteState: property.SetMethod != null);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum && !IsGenerated(f)))
                {
                    CheckPosition(__context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable);
                }

                var methods = type.GetMethods(flags).Where(m => !IsGenerated(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(flags).Where(c => !IsGenerated(c))))
                {
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(__context.Create(methodInfo.ReturnParameter), $"{type.Name}.{method.Name}()", visited, failures, nullable);
                    }

                    foreach (var parameter in method.GetParameters().Where(p => !IsValueByRef(p)))
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})", visited, failures, nullable);
                    }
                }
            }

            return visited;
        }

        private static Type EncryptionType(string name) =>
            typeof(ClientEncryption).Assembly.GetType("MongoDB.Driver.Encryption." + name, throwOnError: true);

        // every type declared in the 18 Task 2 files, including the nested delegate types of Library.Delegates and the private
        // nested loaders of LibraryLoader
        private static Type[] Task2Types()
        {
            var library = EncryptionType("Library");
            var delegates = EncryptionType("Library+Delegates");
            var loader = EncryptionType("LibraryLoader");
            var types = new List<Type> { library, delegates, EncryptionType("Library+StatusType"), loader };
            types.AddRange(delegates.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).OrderBy(t => t.Name));
            types.AddRange(new[] { "FunctionNotFoundException", "ISharedLibraryLoader", "DarwinLibraryLoader", "LinuxLibrary", "WindowsLibrary", "Libdl1", "Libdl2" }
                .Select(n => EncryptionType("LibraryLoader+" + n)));
            types.AddRange(new[]
            {
                "OperatingSystemPlatform", "OperatingSystemHelper", "LogLevel", "CheckableSafeHandle", "ContextSafeHandle", "MongoCryptSafeHandle",
                "BinarySafeHandle", "StatusSafeHandle", "Binary", "PinnedBinary", "Status", "IStatus", "CryptMode", "CipherCallbacks", "HashCallback",
                "HmacShaCallbacks", "SecureRandomCallback", "SigningRSAESPKCSCallback"
            }.Select(EncryptionType));
            return types.ToArray();
        }

        // the only nullable positions of the native layer: the LIBMONGOCRYPT_PATH override (unset by default), dlerror (null
        // when there is no pending error), the exception message (the 1e exception rule) and Binary.ToString (null for a
        // binary without data, O6 (a))
        private static readonly string[] __task2Nullable =
        {
            "LibraryLoader.__libmongocryptLibPath", "Libdl1.dlerror()", "FunctionNotFoundException..ctor(message)", "Binary.ToString()"
        };

        [Fact]
        public void Task2_native_layer_reflection_sweep()
        {
            var types = Task2Types();
            types.Should().HaveCount(107); // Library, Delegates, StatusType, LibraryLoader + 78 delegate types + 7 LibraryLoader nested types + 18 types of the other 16 files

            var failures = new List<string>();
            var visited = SweepAll(types, __task2Nullable, failures);

            visited.Should().HaveCount(309); // every reference position of the 107 types (independent of the annotations)
            failures.Should().BeEmpty();
            __task2Nullable.Should().OnlyContain(key => visited.Contains(key));
        }

        [Fact]
        public void Task2_native_layer_pins()
        {
            // the marshaller always creates the SafeHandle (a native NULL gives IsInvalid), so handle results are non-null
            var delegates = EncryptionType("Library+Delegates");
            foreach (var name in new[] { "mongocrypt_new", "mongocrypt_status_new", "mongocrypt_binary_new", "mongocrypt_binary_new_from_data", "mongocrypt_ctx_new" })
            {
                Return(delegates.GetNestedType(name).GetMethod("Invoke")).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            // [MarshalAs(UnmanagedType.LPStr)] string parameters: every caller checks for null first or passes a guarded value
            foreach (var name in new[] { "mongocrypt_setopt_append_crypt_shared_lib_search_path", "mongocrypt_setopt_set_crypt_shared_lib_path_override", "mongocrypt_ctx_setopt_algorithm", "mongocrypt_ctx_setopt_query_type" })
            {
                AssertParameters(delegates.GetNestedType(name).GetMethod("Invoke"));
            }

            Property(typeof(Library), "Version").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(typeof(Binary), "ToString", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.Nullable);
            Return(Method(typeof(Binary), "ToArray", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Method(typeof(Status), "SetStatus", typeof(uint), typeof(string)));
            Return(Method(EncryptionType("HashCallback"), "CalculateHash", typeof(byte[]))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(EncryptionType("HmacShaCallbacks"), "CalculateHash", typeof(byte[]), typeof(byte[]), typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Method(EncryptionType("LibraryLoader+Libdl1"), "dlerror", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.Nullable);
            Field(EncryptionType("LibraryLoader"), "__libmongocryptLibPath").ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Library_Version_is_not_empty()
        {
            Library.Version.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public void Status_SetStatus_then_ThrowExceptionIfNeeded_throws_CryptException_with_the_message()
        {
            using var status = new Status();
            status.ThrowExceptionIfNeeded(); // a new status is OK

            status.SetStatus(1, "boom");

            var exception = Record.Exception(() => status.ThrowExceptionIfNeeded());
            exception.Should().BeOfType<CryptException>().Which.Message.Should().Be("boom");
        }

        [Fact]
        public void Binary_without_data_has_an_empty_array_and_a_null_string()
        {
            using var binary = new Binary();

            binary.Length.Should().Be(0);
            binary.Data.Should().Be(IntPtr.Zero);
            binary.ToArray().Should().BeEmpty();
            binary.ToString().Should().BeNull(); // O6 (a): Marshal.PtrToStringAnsi(IntPtr.Zero) is null
        }

        // ---- Task 3: crypt client, context, options and KMS primitives ----

        // every type declared in the 9 Task 3 files
        private static Type[] Task3Types() =>
            new[]
            {
                "CryptClient", "CryptClientFactory", "CryptContext", "CryptContext+StateCode", "CryptOptions", "KmsCredentials", "KmsKeyId",
                "KmsRequest", "KmsRequestCollection", "LibmongocryptExtensionsMethods"
            }.Select(EncryptionType).ToArray();

        // the only nullable positions: the crypt_shared version (null when crypt_shared is not loaded, O6 (a)), the optional
        // explicit-encryption inputs (each is null-checked), the end of the KMS request sequence, the optional CryptOptions
        // inputs (each is null-checked by CryptClientFactory.Create) and the optional KmsKeyId inputs
        private static readonly string[] __task3Nullable =
        {
            "CryptClient.CryptSharedLibraryVersion",
            "CryptClient.StartExplicitEncryptionContext(keyId)", "CryptClient.StartExplicitEncryptionContext(keyAltName)",
            "CryptClient.StartExplicitEncryptionContext(queryType)", "CryptClient.StartExplicitEncryptionContext(rangeOptions)",
            "CryptClient.StartExplicitEncryptionContext(stringOptions)",
            "CryptContext.GetNextKmsMessageRequest()",
            "CryptOptions.CryptSharedLibPath", "CryptOptions.CryptSharedLibSearchPath", "CryptOptions.EncryptedFieldsMap", "CryptOptions.Schema",
            "CryptOptions..ctor(schema)", "CryptOptions..ctor(encryptedFieldsMap)", "CryptOptions..ctor(cryptSharedLibPath)",
            "CryptOptions..ctor(cryptSharedLibSearchPath)",
            "KmsKeyId._dataKeyOptionsBytes", "KmsKeyId._keyMaterialBytes", "KmsKeyId.DataKeyOptionsBytes", "KmsKeyId.KeyMaterialBytes",
            "KmsKeyId..ctor(dataKeyOptionsBytes)", "KmsKeyId..ctor(alternateKeyNameBytes)", "KmsKeyId..ctor(keyMaterialBytes)"
        };

        // the alternate key name elements are nullable: a blank DataKeyOptions alternate key name is wrapped as null
        private static readonly string[] __task3NullableElements =
        {
            "KmsKeyId._alternateKeyNameBytes nested Byte[] is Nullable", "KmsKeyId.AlternateKeyNameBytes nested Byte[] is Nullable",
            "KmsKeyId..ctor(alternateKeyNameBytes) nested Byte[] is Nullable"
        };

        [Fact]
        public void Task3_crypt_client_and_kms_reflection_sweep()
        {
            var types = Task3Types();

            var failures = new List<string>();
            var visited = SweepAll(types, __task3Nullable, failures);

            visited.Should().HaveCount(99); // every reference position of the 10 types (independent of the annotations)
            failures.Should().BeEquivalentTo(__task3NullableElements);
            __task3Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task3Nullable.Contains(key)).Should().HaveCount(23); // CryptOptions..ctor(schema) is visited twice
        }

        [Fact]
        public void Task3_crypt_client_and_kms_pins()
        {
            Property(typeof(CryptClient), "CryptSharedLibraryVersion").ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(
                Method(typeof(CryptClient), "StartExplicitEncryptionContext", typeof(byte[]), typeof(byte[]), typeof(string), typeof(long?), typeof(string), typeof(byte[]), typeof(byte[]), typeof(byte[]), typeof(bool)),
                "keyId", "keyAltName", "queryType", "rangeOptions", "stringOptions");
            AssertParameters(Method(typeof(CryptClient), "StartRewrapMultipleDataKeysContext", typeof(KmsKeyId), typeof(byte[])));
            AssertParameters(Method(typeof(CryptClientFactory), "Create", typeof(CryptClientSettings)));
            Return(Method(typeof(CryptContext), "GetNextKmsMessageRequest", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Method(typeof(CryptContext), "SetCredentials", typeof(byte[])));
            Property(typeof(KmsRequest), "Endpoint").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(KmsRequest), "KmsProvider").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(KmsCredentials).GetConstructor(new[] { typeof(byte[]) }));
            var kmsKeyIdConstructor = typeof(KmsKeyId).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Single();
            AssertParameters(kmsKeyIdConstructor, "dataKeyOptionsBytes", "alternateKeyNameBytes", "keyMaterialBytes");
            Param(kmsKeyIdConstructor, "alternateKeyNameBytes").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(KmsKeyId), "AlternateKeyNameBytes").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(KmsKeyId), "AlternateKeyNameBytes").GenericTypeArguments[0].ReadState.Should().Be(NullabilityState.Nullable);
        }

        private static CryptClient CreateLocalCryptClient() =>
            CryptClientFactory.Create(new CryptClientSettings(
                bypassQueryAnalysis: null,
                cryptSharedLibPath: null,
                cryptSharedLibSearchPath: null,
                encryptedFieldsMap: null,
                isCryptSharedLibRequired: null,
                kmsProviders: CreateLocalKmsProviders(),
                schemaMap: null));

        [Fact]
        public void CryptClientFactory_Create_with_a_local_provider_has_no_crypt_shared_version()
        {
            using var cryptClient = CreateLocalCryptClient();

            cryptClient.CryptSharedLibraryVersion.Should().BeNull(); // O6 (a): crypt_shared is not configured
        }

        [Fact]
        public void CryptClientFactory_Create_without_a_kms_provider_throws()
        {
            var settings = new CryptClientSettings(null, null, null, null, null, kmsProviders: null, schemaMap: null);

            var exception = Record.Exception(() => CryptClientFactory.Create(settings));

            exception.Should().BeOfType<ArgumentException>();
        }

        [Fact]
        public void CryptOptions_KmsCredentials_KmsKeyId_null_tolerance()
        {
            Record.Exception(() => new CryptOptions(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("credentials");
            Record.Exception(() => new KmsCredentials(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("credentialsBytes");

            var options = new CryptOptions(Array.Empty<KmsCredentials>());
            options.Schema.Should().BeNull();
            options.EncryptedFieldsMap.Should().BeNull();
            options.CryptSharedLibPath.Should().BeNull();
            options.CryptSharedLibSearchPath.Should().BeNull();

            var kmsKeyId = new KmsKeyId(null);
            kmsKeyId.DataKeyOptionsBytes.Should().BeNull();
            kmsKeyId.KeyMaterialBytes.Should().BeNull();
            kmsKeyId.AlternateKeyNameBytes.Should().BeEmpty();
        }

        [Fact]
        public void A_create_data_key_context_for_the_local_provider_has_no_kms_request()
        {
            using var cryptClient = CreateLocalCryptClient();
            using var context = cryptClient.StartCreateDataKeyContext(new KmsKeyId(new BsonDocument("provider", "local").ToBson()));

            context.State.Should().NotBe(CryptContext.StateCode.MONGOCRYPT_CTX_NEED_KMS);
            context.GetNextKmsMessageRequest().Should().BeNull();
        }

        [Fact]
        public void A_create_data_key_context_for_aws_has_a_kms_request_with_an_endpoint_and_a_provider()
        {
            var awsCredentials = new KmsCredentials(new BsonDocument("aws", new BsonDocument { { "accessKeyId", "dummy" }, { "secretAccessKey", "dummy" } }).ToBson());
            using var cryptClient = CryptClientFactory.Create(new CryptOptions(new[] { awsCredentials }));
            var dataKeyOptions = new BsonDocument { { "provider", "aws" }, { "key", "cmk" }, { "region", "us-east-1" } };
            using var context = cryptClient.StartCreateDataKeyContext(new KmsKeyId(dataKeyOptions.ToBson()));

            context.State.Should().Be(CryptContext.StateCode.MONGOCRYPT_CTX_NEED_KMS);
            using var request = context.GetNextKmsMessageRequest();
            request.Should().NotBeNull();
            request.Endpoint.Should().NotBeNullOrEmpty(); // O6 (a)
            request.KmsProvider.Should().Be("aws"); // O6 (a)
            using var message = request.GetMessage();
            message.ToArray().Should().NotBeEmpty();
        }

        [Fact]
        public void A_null_alternate_key_name_element_throws_NullReferenceException_when_the_context_starts()
        {
            // pre-existing: a blank DataKeyOptions alternate key name is wrapped as a null byte[] that reaches PinnedBinary
            using var cryptClient = CreateLocalCryptClient();
            var kmsKeyId = new KmsKeyId(new BsonDocument("provider", "local").ToBson(), new byte[][] { null });

            kmsKeyId.AlternateKeyNameBytes.Should().Equal(new byte[][] { null });
            Record.Exception(() => cryptClient.StartCreateDataKeyContext(kmsKeyId)).Should().BeOfType<NullReferenceException>();
        }

        // ---- Task 4: controllers, KMS stream factory and mongocryptd factory ----

        // every type declared in the 5 Task 4 files (the private NetworkStreamFactory is nested in LibMongoCryptControllerBase)
        private static Type[] Task4Types() =>
            new[]
            {
                "LibMongoCryptControllerBase", "LibMongoCryptControllerBase+NetworkStreamFactory", "AutoEncryptionLibMongoCryptController",
                "ExplicitEncryptionLibMongoCryptController", "KmsConnectorStreamFactory", "MongocryptdFactory"
            }.Select(EncryptionType).ToArray();

        // the only nullable positions: the optional KMS connector (null connects directly), the database name of the state
        // machine (decryption and the explicit contexts pass null, O6 (c)), the ProcessStates result (null for a DONE without
        // READY, O2), ToBsonIfNotNull (O1), the auto controller's optional internal and metadata clients and crypt_shared
        // version, the explicit controller's key lookups (null for a missing key) and optional options (O4) and blank
        // alternate key names, the connector result checked by EnsureConnectResult, and the mongocryptd factory's optional
        // inputs and out values (O1: [NotNullWhen(true)])
        private static readonly string[] __task4Nullable =
        {
            "LibMongoCryptControllerBase..ctor(kmsConnector)",
            "LibMongoCryptControllerBase.ProcessState(databaseName)", "LibMongoCryptControllerBase.ProcessStateAsync(databaseName)",
            "LibMongoCryptControllerBase.ProcessStates(databaseName)", "LibMongoCryptControllerBase.ProcessStatesAsync(databaseName)",
            "LibMongoCryptControllerBase.ProcessStates()",
            "LibMongoCryptControllerBase.ToBsonIfNotNull()", "LibMongoCryptControllerBase.ToBsonIfNotNull(value)",
            "AutoEncryptionLibMongoCryptController._internalClient", "AutoEncryptionLibMongoCryptController._metadataClient",
            "AutoEncryptionLibMongoCryptController..ctor(internalClient)", "AutoEncryptionLibMongoCryptController..ctor(metadataClient)",
            "AutoEncryptionLibMongoCryptController.CryptSharedLibraryVersion()",
            "AutoEncryptionLibMongoCryptController.ProcessState(databaseName)", "AutoEncryptionLibMongoCryptController.ProcessStateAsync(databaseName)",
            "AutoEncryptionLibMongoCryptController.ProcessNeedCollectionInfoState(databaseName)",
            "AutoEncryptionLibMongoCryptController.ProcessNeedCollectionInfoStateAsync(databaseName)",
            "AutoEncryptionLibMongoCryptController.ProcessNeedMongoMarkingsState(databaseName)",
            "AutoEncryptionLibMongoCryptController.ProcessNeedMongoMarkingsStateAsync(databaseName)",
            "ExplicitEncryptionLibMongoCryptController.AddAlternateKeyName()", "ExplicitEncryptionLibMongoCryptController.GetKey()",
            "ExplicitEncryptionLibMongoCryptController.GetKeyByAlternateKeyName()", "ExplicitEncryptionLibMongoCryptController.RemoveAlternateKeyName()",
            "ExplicitEncryptionLibMongoCryptController.CreateDataKey(dataKeyOptions)", "ExplicitEncryptionLibMongoCryptController.CreateDataKeyAsync(dataKeyOptions)",
            "ExplicitEncryptionLibMongoCryptController.RewrapManyDataKey(options)", "ExplicitEncryptionLibMongoCryptController.RewrapManyDataKeyAsync(options)",
            "ExplicitEncryptionLibMongoCryptController.GetKmsKeyId(kmsProvider)", "ExplicitEncryptionLibMongoCryptController.GetKmsKeyId(dataKeyOptions)",
            "ExplicitEncryptionLibMongoCryptController.GetWrappedAlternateKeyNameBytes(value)",
            "ExplicitEncryptionLibMongoCryptController.GetWrappedAlternateKeyNameBytes()",
            "KmsConnectorStreamFactory.EnsureConnectResult(stream)",
            "MongocryptdFactory._eventSubscriber", "MongocryptdFactory..ctor(extraOptions)", "MongocryptdFactory..ctor(eventSubscriber)",
            "MongocryptdFactory.ShouldMongocryptdBeSpawned(path)", "MongocryptdFactory.ShouldMongocryptdBeSpawned(args)"
        };

        // the async twins of the nullable results: Task<byte[]?> and Task<BsonDocument?>
        private static readonly string[] __task4NullableElements =
        {
            "LibMongoCryptControllerBase.ProcessStatesAsync() nested Byte[] is Nullable",
            "ExplicitEncryptionLibMongoCryptController.AddAlternateKeyNameAsync() nested BsonDocument is Nullable",
            "ExplicitEncryptionLibMongoCryptController.GetKeyAsync() nested BsonDocument is Nullable",
            "ExplicitEncryptionLibMongoCryptController.GetKeyByAlternateKeyNameAsync() nested BsonDocument is Nullable",
            "ExplicitEncryptionLibMongoCryptController.RemoveAlternateKeyNameAsync() nested BsonDocument is Nullable"
        };

        [Fact]
        public void Task4_controllers_and_factories_reflection_sweep()
        {
            var types = Task4Types();

            var failures = new List<string>();
            var visited = SweepAll(types, __task4Nullable, failures);

            visited.Should().HaveCount(178); // every reference position of the 6 types (independent of the annotations)
            failures.Should().BeEquivalentTo(__task4NullableElements);
            __task4Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task4Nullable.Contains(key)).Should().HaveCount(__task4Nullable.Length);
        }

        // The implementer's members carry the interface's nullability, nested type arguments included (CS8766/CS8767 otherwise).
        private static void AssertInterfaceParity(Type implementer, Type @interface)
        {
            var map = implementer.GetInterfaceMap(@interface);
            map.InterfaceMethods.Should().NotBeEmpty();
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var interfaceMethod = map.InterfaceMethods[i];
                var targetMethod = map.TargetMethods[i];
                if (!interfaceMethod.ReturnType.IsValueType && interfaceMethod.ReturnType != typeof(void))
                {
                    var expected = Return(interfaceMethod);
                    var actual = Return(targetMethod);
                    actual.ReadState.Should().Be(expected.ReadState, $"{implementer.Name}.{targetMethod.Name} return vs {@interface.Name}");
                    GenericArgumentStates(actual).Should().Equal(GenericArgumentStates(expected), $"{implementer.Name}.{targetMethod.Name} return type arguments vs {@interface.Name}");
                }

                var interfaceParameters = interfaceMethod.GetParameters();
                var targetParameters = targetMethod.GetParameters();
                for (var j = 0; j < interfaceParameters.Length; j++)
                {
                    if (interfaceParameters[j].ParameterType.IsValueType)
                    {
                        continue;
                    }

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                }
            }
        }

        [Fact]
        public void Task4_interface_parity()
        {
            var autoController = EncryptionType("AutoEncryptionLibMongoCryptController");
            AssertInterfaceParity(autoController, typeof(IAutoEncryptionLibMongoCryptController));
            AssertInterfaceParity(autoController, typeof(MongoDB.Driver.Core.WireProtocol.IBinaryCommandFieldEncryptor));
            AssertInterfaceParity(autoController, typeof(MongoDB.Driver.Core.WireProtocol.IBinaryDocumentFieldDecryptor));
            AssertInterfaceParity(EncryptionType("KmsConnectorStreamFactory"), typeof(MongoDB.Driver.Core.Connections.IStreamFactory));
            AssertInterfaceParity(EncryptionType("LibMongoCryptControllerBase+NetworkStreamFactory"), typeof(MongoDB.Driver.Core.Connections.IStreamFactory));
        }

        [Fact]
        public void Task4_controllers_and_factories_pins()
        {
            var controllerBase = EncryptionType("LibMongoCryptControllerBase");
            var processStates = Methods(controllerBase, "ProcessStates").Single();
            Return(processStates).ReadState.Should().Be(NullabilityState.Nullable); // O2
            AssertParameters(processStates, "databaseName");
            var processStatesAsync = Methods(controllerBase, "ProcessStatesAsync").Single();
            GenericArgumentStates(Return(processStatesAsync)).Should().Equal(NullabilityState.Nullable); // O2
            AssertParameters(processStatesAsync, "databaseName");
            AssertParameters(Methods(controllerBase, "ProcessState").Single(), "databaseName"); // O6 (c)
            AssertParameters(Methods(controllerBase, "ProcessStateAsync").Single(), "databaseName");
            var toBsonIfNotNull = Methods(controllerBase, "ToBsonIfNotNull").Single();
            Return(toBsonIfNotNull).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(toBsonIfNotNull, "value");
            FlowAttributes(toBsonIfNotNull.ReturnParameter).Should().Equal("NotNullIfNotNullAttribute(value)"); // O1
            AssertParameters(controllerBase.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(), "kmsConnector");
            Property(controllerBase, "KeyVaultClient").ReadState.Should().Be(NullabilityState.NotNull);

            var autoController = EncryptionType("AutoEncryptionLibMongoCryptController");
            AssertParameters(Methods(autoController, "Create").Single());
            Return(Methods(autoController, "Create").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(autoController.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(), "internalClient", "metadataClient");
            Return(Methods(autoController, "CryptSharedLibraryVersion").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(autoController, "EncryptFields").Single());
            Return(Methods(autoController, "EncryptFields").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(autoController, "DecryptFields").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            var explicitController = typeof(ExplicitEncryptionLibMongoCryptController);
            foreach (var name in new[] { "AddAlternateKeyName", "GetKey", "GetKeyByAlternateKeyName", "RemoveAlternateKeyName" })
            {
                Return(Methods(explicitController, name).Single()).ReadState.Should().Be(NullabilityState.Nullable, name);
                GenericArgumentStates(Return(Methods(explicitController, name + "Async").Single())).Should().Equal(new[] { NullabilityState.Nullable }, name + "Async");
            }

            AssertParameters(Methods(explicitController, "CreateDataKey").Single(), "dataKeyOptions"); // O4
            AssertParameters(Methods(explicitController, "CreateDataKeyAsync").Single(), "dataKeyOptions");
            AssertParameters(Methods(explicitController, "RewrapManyDataKey").Single(), "options"); // O4
            AssertParameters(Methods(explicitController, "RewrapManyDataKeyAsync").Single(), "options");
            AssertParameters(explicitController.GetConstructors().Single());
            Return(Methods(explicitController, "DecryptField").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(explicitController, "EncryptField").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(explicitController, "GetKeys").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            var streamFactory = EncryptionType("KmsConnectorStreamFactory");
            AssertParameters(Methods(streamFactory, "EnsureConnectResult").Single(), "stream");
            Return(Methods(streamFactory, "EnsureConnectResult").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(streamFactory.GetConstructors().Single());

            AssertParameters(typeof(MongocryptdFactory).GetConstructors().Single(), "extraOptions", "eventSubscriber");
            var shouldBeSpawned = Methods(typeof(MongocryptdFactory), "ShouldMongocryptdBeSpawned").Single();
            AssertParameters(shouldBeSpawned, "path", "args");
            foreach (var parameter in shouldBeSpawned.GetParameters())
            {
                FlowAttributes(parameter).Should().Equal(new[] { "NotNullWhenAttribute(True)" }, parameter.Name); // O1
            }

            AssertParameters(Methods(typeof(MongocryptdFactory), "StartProcess").Single());
        }

        [Fact]
        public void KmsConnectorStreamFactory_rejects_a_null_connector_and_a_null_stream()
        {
            Record.Exception(() => new KmsConnectorStreamFactory(null)).Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("kmsConnector");

            var connector = new Mock<IKmsConnector>();
            connector.Setup(c => c.Connect(It.IsAny<KmsConnectionContext>(), It.IsAny<System.Threading.CancellationToken>())).Returns((System.IO.Stream)null);
            connector.Setup(c => c.ConnectAsync(It.IsAny<KmsConnectionContext>(), It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync((System.IO.Stream)null);
            var subject = new KmsConnectorStreamFactory(connector.Object);
            var endPoint = new System.Net.DnsEndPoint("h", 1);

            var exception = Record.Exception(() => subject.CreateStream(endPoint, default));
            var asyncException = Record.Exception(() => subject.CreateStreamAsync(endPoint, default).GetAwaiter().GetResult());

            exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("IKmsConnector.Connect returned null.");
            asyncException.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("IKmsConnector.ConnectAsync returned null.");
            connector.Verify(c => c.Connect(It.Is<KmsConnectionContext>(x => x.Host == "h" && x.Port == 1), default), Times.Once);
        }

        [Fact]
        public void ToBsonIfNotNull_returns_null_only_for_null()
        {
            using var cryptClient = CreateLocalCryptClient();
            var options = new ClientEncryptionOptions(Mock.Of<IMongoClient>(), __keyVaultNamespace, CreateLocalKmsProviders());
            var subject = new ExplicitEncryptionLibMongoCryptController(cryptClient, options); // the constructor does not touch the key vault client
            var toBsonIfNotNull = Methods(EncryptionType("LibMongoCryptControllerBase"), "ToBsonIfNotNull").Single();

            toBsonIfNotNull.Invoke(subject, new object[] { null, 0 }).Should().BeNull();
            toBsonIfNotNull.Invoke(subject, new object[] { new BsonDocument("x", 1), 0 }).Should().BeOfType<byte[]>().Which.Should().Equal(new BsonDocument("x", 1).ToBson());
            subject.KeyVaultClient.Should().BeSameAs(options.KeyVaultClient);
        }

        [Fact]
        public void MongocryptdFactory_null_tolerance()
        {
            var subject = new MongocryptdFactory(null, null);

            subject.CreateMongocryptdConnectionString().Should().Be("mongodb://localhost:27020");
            var settings = subject.CreateMongocryptdClientSettings();
            settings.Server.Should().Be(new MongoServerAddress("localhost", 27020));

            subject.ShouldMongocryptdBeSpawned(out var path, out var args).Should().BeTrue(); // never started here
            path.Should().NotBeNullOrEmpty();
            args.Should().NotBeNullOrEmpty();

            new MongocryptdFactory(null, bypassQueryAnalysis: true).ShouldMongocryptdBeSpawned(out path, out args).Should().BeFalse();
            path.Should().BeNull();
            args.Should().BeNull();
        }

        // ---- Task 5: public facade: ClientEncryption, CsfleSchemaBuilder and the extension registration ----

        // every public type declared in the 3 Task 5 files
        private static readonly Type[] __task5Types =
        {
            typeof(ClientEncryption), typeof(CsfleSchemaBuilder), typeof(EncryptedCollectionBuilder<>), typeof(ExtensionManagerExtensions)
        };

        // the only nullable positions: the key lookups (null for a missing key; their async twins are below), the optional
        // data key options, rewrap options and master key (O4) and the optional BSON types of a property (null renders no
        // bsonType)
        private static readonly string[] __task5Nullable =
        {
            "ClientEncryption.AddAlternateKeyName()", "ClientEncryption.GetKey()", "ClientEncryption.GetKeyByAlternateKeyName()",
            "ClientEncryption.RemoveAlternateKeyName()",
            "ClientEncryption.CreateDataKey(dataKeyOptions)", "ClientEncryption.CreateDataKeyAsync(dataKeyOptions)",
            "ClientEncryption.RewrapManyDataKey(options)", "ClientEncryption.RewrapManyDataKeyAsync(options)",
            "ClientEncryption.CreateEncryptedCollection(masterKey)", "ClientEncryption.CreateEncryptedCollectionAsync(masterKey)",
            "EncryptedCollectionBuilder`1.PatternProperty(bsonTypes)", "EncryptedCollectionBuilder`1.Property(bsonTypes)"
        };

        // the async twins of the nullable key lookups: Task<BsonDocument?>
        private static readonly string[] __task5NullableElements =
        {
            "ClientEncryption.AddAlternateKeyNameAsync() nested BsonDocument is Nullable",
            "ClientEncryption.GetKeyAsync() nested BsonDocument is Nullable",
            "ClientEncryption.GetKeyByAlternateKeyNameAsync() nested BsonDocument is Nullable",
            "ClientEncryption.RemoveAlternateKeyNameAsync() nested BsonDocument is Nullable"
        };

        [Fact]
        public void Task5_public_facade_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = Sweep(__task5Types, __task5Nullable, failures);

            failures.Should().BeEquivalentTo(__task5NullableElements);
            __task5Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Count(key => __task5Nullable.Contains(key)).Should().Be(13); // 4 results, 6 O4 parameters, 3 bsonTypes (2 Property overloads)
            visited.Should().HaveCount(91); // every reference position of the 4 public types (independent of the annotations)
        }

        [Fact]
        public void Task5_ClientEncryption_sync_async_pairs_are_annotated_identically()
        {
            var methods = typeof(ClientEncryption).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            var pairs = methods
                .Where(m => m.Name.EndsWith("Async"))
                .Select(a => (Async: a, Sync: methods.Single(m => m.Name == a.Name.Substring(0, a.Name.Length - "Async".Length))))
                .ToList();

            pairs.Should().HaveCount(12);
            foreach (var (async, sync) in pairs)
            {
                async.GetParameters().Select(p => p.Name).Should().Equal(sync.GetParameters().Select(p => p.Name), async.Name);
                async.GetParameters().Select(p => __context.Create(p).ReadState).Should().Equal(sync.GetParameters().Select(p => __context.Create(p).ReadState), async.Name);
                Return(async).ReadState.Should().Be(NullabilityState.NotNull, async.Name);
                Return(async).GenericTypeArguments.Single().ReadState.Should().Be(Return(sync).ReadState, async.Name);
            }
        }

        [Fact]
        public void Task5_non_public_members()
        {
            var ensureEncryptedData = Methods(typeof(ClientEncryption), "EnsureEncryptedData").Single();
            AssertParameters(ensureEncryptedData, "encryptedValue");
            NullableFlag(ensureEncryptedData.ReturnParameter, 0).Should().Be(1); // TEncryptedValue, not TEncryptedValue?
            var iterateEmptyKeyIds = Methods(typeof(ClientEncryption), "IterateEmptyKeyIds").Single();
            AssertParameters(iterateEmptyKeyIds, "encryptedFields");
            Return(iterateEmptyKeyIds).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(iterateEmptyKeyIds)).Should().Equal(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(ClientEncryption), "ModifyEncryptedFields").Single());
            AssertParameters(typeof(ClientEncryption).GetConstructors().Single());
            Field(typeof(ClientEncryption), "_cryptClient").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(ClientEncryption), "_libMongoCryptController").ReadState.Should().Be(NullabilityState.NotNull);

            var schemas = Field(typeof(CsfleSchemaBuilder), "_schemas");
            schemas.ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(schemas).Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull);

            var builder = typeof(EncryptedCollectionBuilder<>);
            Field(builder, "_schema").ReadState.Should().Be(NullabilityState.NotNull);
            Field(builder, "_args").ReadState.Should().Be(NullabilityState.NotNull);
            var createEncryptDocument = Methods(builder, "CreateEncryptDocument").Single();
            AssertParameters(createEncryptDocument, "bsonTypes");
            Return(createEncryptDocument).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(builder, "Build").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(builder, "AddToPatternProperties").Single());
            AssertParameters(Methods(builder, "AddToProperties").Single());
            Return(Methods(builder, "MapCsfleEncryptionAlgorithmToString").Single()).ReadState.Should().Be(NullabilityState.NotNull);
        }

        private class Task5Document
        {
            public string Ssn { get; set; }
        }

        [Fact]
        public void CsfleSchemaBuilder_renders_optional_bson_types_algorithm_and_key_id()
        {
            var collectionNamespace = CollectionNamespace.FromFullName("db.people");
            var keyId = Guid.Parse("6f4af470-00d1-401f-ac39-f45902a0c0c8");

            var schema = CsfleSchemaBuilder.Create(b => b.Encrypt<Task5Document>(collectionNamespace, e => e.Property(x => x.Ssn, BsonType.String, EncryptionAlgorithm.AEAD_AES_256_CBC_HMAC_SHA_512_Deterministic, keyId))).Build();
            var withoutBsonType = CsfleSchemaBuilder.Create(b => b.Encrypt<Task5Document>(collectionNamespace, e => e.Property(x => x.Ssn, bsonTypes: null, algorithm: EncryptionAlgorithm.AEAD_AES_256_CBC_HMAC_SHA_512_Random))).Build();
            var defaultsOnly = CsfleSchemaBuilder.Create(b => b.Encrypt<Task5Document>(collectionNamespace, e => e.Property("ssn").PatternProperty("^x"))).Build();

            schema.Keys.Should().Equal("db.people");
            schema["db.people"].Should().Be(BsonDocument.Parse("""{ "bsonType" : "object", "properties" : { "Ssn" : { "encrypt" : { "bsonType" : "string", "algorithm" : "AEAD_AES_256_CBC_HMAC_SHA_512-Deterministic", "keyId" : [{ "$binary" : { "base64" : "b0r0cADRQB+sOfRZAqDAyA==", "subType" : "04" } }] } } } }"""));
            withoutBsonType["db.people"].Should().Be(BsonDocument.Parse("""{ "bsonType" : "object", "properties" : { "Ssn" : { "encrypt" : { "algorithm" : "AEAD_AES_256_CBC_HMAC_SHA_512-Random" } } } }"""));
            defaultsOnly["db.people"].Should().Be(BsonDocument.Parse("""{ "bsonType" : "object", "properties" : { "ssn" : { "encrypt" : { } } }, "patternProperties" : { "^x" : { "encrypt" : { } } } }"""));
        }

        [Fact]
        public void CsfleSchemaBuilder_guards()
        {
            var collectionNamespace = CollectionNamespace.FromFullName("db.people");

            Record.Exception(() => CsfleSchemaBuilder.Create(b => b.Encrypt<Task5Document>(collectionNamespace, e => e.EncryptMetadata()))).Should().BeOfType<ArgumentException>();
            Record.Exception(() => CsfleSchemaBuilder.Create(b => b.Encrypt<Task5Document>(collectionNamespace, e => e.Property(x => x.Ssn, bsonTypes: Array.Empty<BsonType>()))))
                .Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("bsonTypes");
            Record.Exception(() => CsfleSchemaBuilder.Create(_ => { }).Build()).Should().BeOfType<InvalidOperationException>();
        }

        [Fact]
        public void ClientEncryption_constructs_and_disposes_offline_and_rejects_a_non_encrypted_result_and_null_encrypted_fields()
        {
            var options = new ClientEncryptionOptions(Mock.Of<IMongoClient>(), __keyVaultNamespace, CreateLocalKmsProviders());
            var subject = new ClientEncryption(options); // the constructor does not touch the key vault client

            var ensureEncryptedData = Methods(typeof(ClientEncryption), "EnsureEncryptedData").Single().MakeGenericMethod(typeof(BsonBinaryData));
            var binary = new BsonBinaryData(new byte[] { 1 }, BsonBinarySubType.Encrypted);
            ensureEncryptedData.Invoke(subject, new object[] { binary }).Should().BeSameAs(binary);
            Record.Exception(() => ensureEncryptedData.Invoke(subject, new object[] { null })).InnerException
                .Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("The encrypted data must be BsonBinaryData, but was null.");

            var iterateEmptyKeyIds = Methods(typeof(ClientEncryption), "IterateEmptyKeyIds").Single();
            var empty = (IEnumerable<BsonDocument>)iterateEmptyKeyIds.Invoke(null, new object[] { null }); // an iterator: nothing runs yet
            Record.Exception(() => empty.ToList()).Should().BeOfType<InvalidOperationException>();
            var fields = BsonDocument.Parse("""{ "fields" : [{ "path" : "a", "keyId" : null }, { "path" : "b", "keyId" : 1 }, 5, { "path" : "c" }] }""");
            ((IEnumerable<BsonDocument>)iterateEmptyKeyIds.Invoke(null, new object[] { fields })).Select(f => f["path"].AsString).Should().Equal("a");

            subject.Dispose();
            subject.Dispose();
        }

        [Fact]
        public void AddAutoEncryption_returns_the_same_extension_manager()
        {
            var manager = new ExtensionManager(); // never the global MongoClientSettings.Extensions

            manager.AddAutoEncryption().Should().BeSameAs(manager);
        }
    }
}
#endif
