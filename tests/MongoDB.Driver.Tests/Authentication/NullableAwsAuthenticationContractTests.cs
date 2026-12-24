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
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver.Authentication;
using MongoDB.Driver.Authentication.AWS;
using MongoDB.Driver.Authentication.AWS.CredentialsSources;
using MongoDB.Driver.Authentication.AWS.SaslSteps;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using MongoDB.Driver.Encryption;
using Xunit;

namespace MongoDB.Driver.Tests.Authentication
{
    // Contract tests for the nullable rollout of the MongoDB.Driver.Authentication.AWS project (Pass 1p): annotations that
    // encode a deliberate decision must be visible to consumers through reflection. These tests never connect to a server,
    // never resolve credentials from the environment (AWSFallbackCredentialsSource is never called) and register nothing
    // globally.
    public class NullableAwsAuthenticationContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, string name) =>
            __context.Create(method.GetParameters().Single(p => p.Name == name));

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
        }

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(field);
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
        // and bare generic type parameters are skipped.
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

        // The nullable flow attributes (System.Diagnostics.CodeAnalysis) on a parameter or return parameter, as "Name(args)".
        private static string[] FlowAttributes(ParameterInfo parameter) =>
            parameter.CustomAttributes
                .Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis")
                .Select(a => a.AttributeType.Name + "(" + string.Join(",", a.ConstructorArguments.Select(c => c.Value)) + ")")
                .OrderBy(s => s)
                .ToArray();

        // The read states of the nested type arguments, depth first (value types read NotNull, Nullable<T> reads Nullable).
        private static NullabilityState[] GenericArgumentStates(NullabilityInfo info) =>
            info.GenericTypeArguments.SelectMany(a => new[] { a.ReadState }.Concat(GenericArgumentStates(a))).ToArray();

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

        // every reference-typed position of ALL the members declared by the types, public or not (properties, fields, method
        // and constructor parameters and results; compiler-generated members are skipped), keyed "Type.Property",
        // "Type.Method(parameter)", "Type.Method()" (return)
        private static List<string> SweepAll(IEnumerable<Type> types, string[] nullable, ICollection<string> failures)
        {
            var visited = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static bool IsGenerated(MemberInfo m) => m.Name.StartsWith("<") || m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false);
            static bool IsValueByRef(ParameterInfo p) => p.ParameterType.IsByRef && p.ParameterType.GetElementType().IsValueType;
            foreach (var type in types)
            {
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

        // The implementer's members carry the interface's nullability, nested type arguments included (tuple elements of a
        // value-tuple result too) and the flow attributes (CS8764-CS8767/CS8633 otherwise).
        private static void AssertInterfaceParity(Type implementer, Type @interface)
        {
            var map = implementer.GetInterfaceMap(@interface);
            map.InterfaceMethods.Should().NotBeEmpty();
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var interfaceMethod = map.InterfaceMethods[i];
                var targetMethod = map.TargetMethods[i];
                if (interfaceMethod.ReturnType != typeof(void))
                {
                    var expected = Return(interfaceMethod);
                    var actual = Return(targetMethod);
                    if (!interfaceMethod.ReturnType.IsValueType)
                    {
                        actual.ReadState.Should().Be(expected.ReadState, $"{implementer.Name}.{targetMethod.Name} return vs {@interface.Name}");
                    }

                    GenericArgumentStates(actual).Should().Equal(GenericArgumentStates(expected), $"{implementer.Name}.{targetMethod.Name} return type arguments vs {@interface.Name}");
                    FlowAttributes(targetMethod.ReturnParameter).Should().Equal(FlowAttributes(interfaceMethod.ReturnParameter), $"{implementer.Name}.{targetMethod.Name} return flow attributes vs {@interface.Name}");
                }

                var interfaceParameters = interfaceMethod.GetParameters();
                var targetParameters = targetMethod.GetParameters();
                for (var j = 0; j < interfaceParameters.Length; j++)
                {
                    FlowAttributes(targetParameters[j]).Should().Equal(FlowAttributes(interfaceParameters[j]), $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} flow attributes vs {@interface.Name}");
                    if (interfaceParameters[j].ParameterType.IsValueType)
                    {
                        continue;
                    }

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                }
            }
        }

        // ---- Task 1: credentials, credential sources, signing, clock/RNG and the KMS provider ----

        // every type declared in the 9 Task 1 files (SystemClock.cs also declares IClock)
        private static readonly Type[] __task1Types =
        {
            typeof(AWSCredentials), typeof(IAWSCredentialsSource), typeof(AWSInstanceCredentialsSource), typeof(AWSFallbackCredentialsSource),
            typeof(AWSKmsProvider), typeof(AWSSignatureVersion4), typeof(IRandomByteGenerator), typeof(RandomByteGenerator), typeof(SystemClock),
            typeof(IClock)
        };

        // the only nullable positions: the session token (absent for permanent credentials; the SigV4 request then has no
        // X-Amz-Security-Token header)
        private static readonly string[] __task1Nullable =
        {
            "AWSCredentials..ctor(sessionToken)", "AWSCredentials.SessionToken",
            "AWSSignatureVersion4.CreateAuthorizationRequest(sessionToken)", "AWSSignatureVersion4.GetRequestHeaders(sessionToken)"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task1Types, __task1Nullable, failures);

            failures.Should().BeEmpty();
            __task1Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task1Nullable.Contains(key)).Should().HaveCount(__task1Nullable.Length);
            visited.Should().HaveCount(55); // every reference position of the 10 types (independent of the annotations): 6 + 2 + 4 + 5 + 3 + 31 + 1 + 2 + 1 + 0
        }

        [Fact]
        public void Task1_pins()
        {
            AssertParameters(typeof(AWSCredentials).GetConstructors().Single(), "sessionToken");
            Property(typeof(AWSCredentials), "AccessKeyId").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(AWSCredentials), "SecretAccessKey").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(AWSCredentials), "SessionToken").ReadState.Should().Be(NullabilityState.Nullable);

            var createAuthorizationRequest = Methods(typeof(AWSSignatureVersion4), "CreateAuthorizationRequest").Single();
            AssertParameters(createAuthorizationRequest, "sessionToken"); // the out authorizationHeader and timestamp are NotNull
            AssertParameters(Methods(typeof(AWSSignatureVersion4), "GetRequestHeaders").Single(), "sessionToken");

            AssertParameters(typeof(AWSInstanceCredentialsSource).GetConstructors().Single());
            AssertParameters(Methods(typeof(AWSFallbackCredentialsSource), "CreateAWSCredentials").Single());
            Field(typeof(AWSFallbackCredentialsSource), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(AWSKmsProvider), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(RandomByteGenerator), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(SystemClock), "Instance").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IRandomByteGenerator), "Generate").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // the sync/async pair of the credentials source is annotated identically
            var getCredentials = Methods(typeof(IAWSCredentialsSource), "GetCredentials").Single();
            var getCredentialsAsync = Methods(typeof(IAWSCredentialsSource), "GetCredentialsAsync").Single();
            Return(getCredentials).ReadState.Should().Be(NullabilityState.NotNull);
            Return(getCredentialsAsync).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(getCredentialsAsync)).Should().Equal(Return(getCredentials).ReadState);

            // the 1m IKmsProvider contract: Task<BsonDocument>, both NotNull
            var getKmsCredentialsAsync = Methods(typeof(AWSKmsProvider), "GetKmsCredentialsAsync").Single();
            Return(getKmsCredentialsAsync).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(getKmsCredentialsAsync)).Should().Equal(NullabilityState.NotNull);
        }

        [Fact]
        public void Task1_interface_parity()
        {
            AssertInterfaceParity(typeof(AWSInstanceCredentialsSource), typeof(IAWSCredentialsSource));
            AssertInterfaceParity(typeof(AWSFallbackCredentialsSource), typeof(IAWSCredentialsSource));
            AssertInterfaceParity(typeof(AWSKmsProvider), typeof(IKmsProvider));
            AssertInterfaceParity(typeof(RandomByteGenerator), typeof(IRandomByteGenerator));
        }

        [Fact]
        public void AWSCredentials_rejects_null_keys_and_accepts_a_null_session_token()
        {
            var accessKeyIdException = Record.Exception(() => new AWSCredentials(null, "secret", null));
            accessKeyIdException.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("accessKeyId");

            var secretAccessKeyException = Record.Exception(() => new AWSCredentials("access", null, null));
            secretAccessKeyException.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("secretAccessKey");

            var credentials = new AWSCredentials("access", "secret", null);
            credentials.AccessKeyId.Should().Be("access");
            credentials.SecretAccessKey.Should().Be("secret");
            credentials.SessionToken.Should().BeNull();
        }

        [Fact]
        public async Task AWSInstanceCredentialsSource_returns_the_same_credentials_sync_and_async()
        {
            var credentials = new AWSCredentials("access", "secret", "token");
            var subject = new AWSInstanceCredentialsSource(credentials);

            subject.GetCredentials(CancellationToken.None).Should().BeSameAs(credentials);
            (await subject.GetCredentialsAsync(CancellationToken.None)).Should().BeSameAs(credentials);
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("token", true)]
        public void CreateAuthorizationRequest_signs_the_security_token_header_only_when_there_is_a_session_token(string sessionToken, bool expectHeader)
        {
            AWSSignatureVersion4.CreateAuthorizationRequest(
                new DateTime(2020, 03, 12, 14, 23, 46),
                "permanentuser",
                "FAKEFAKEFAKEFAKEFAKEfakefakefakefakefake",
                sessionToken,
                new byte[32],
                "sts.amazonaws.com",
                out var authorizationHeader,
                out var timestamp);

            authorizationHeader.Should().StartWith("AWS4-HMAC-SHA256 Credential=permanentuser/20200312/us-east-1/sts/aws4_request, ");
            authorizationHeader.Contains("x-amz-security-token").Should().Be(expectHeader);
            timestamp.Should().Be("20200312T142346Z");
        }

        [Fact]
        public void RandomByteGenerator_and_SystemClock_instances()
        {
            RandomByteGenerator.Instance.Generate(32).Should().HaveCount(32);
            SystemClock.Instance.UtcNow.Kind.Should().Be(DateTimeKind.Utc);
        }

        // ---- Task 2: SASL mechanism, steps and registration ----

        // every type declared in the 4 Task 2 files
        private static readonly Type[] __task2Types =
        {
            typeof(AWSSaslMechanism), typeof(AWSFirstSaslStep), typeof(AWSLastSaslStep), typeof(MongoDB.Driver.Authentication.AWS.ExtensionManagerExtensions)
        };

        // A3 (absent explicit credentials select the fallback chain), the 1g ISaslMechanism/ISaslStep shapes (A1, A4)
        private static readonly string[] __task2Nullable =
        {
            "AWSSaslMechanism.CreateAwsCredentialsFromMongoCredentials(username)", "AWSSaslMechanism.CreateAwsCredentialsFromMongoCredentials(password)",
            "AWSSaslMechanism.CreateAwsCredentialsFromMongoCredentials(properties)", "AWSSaslMechanism.CreateAwsCredentialsFromMongoCredentials()",
            "AWSSaslMechanism.ExtractSessionTokenFromMechanismProperties(properties)", "AWSSaslMechanism.ExtractSessionTokenFromMechanismProperties()",
            "AWSSaslMechanism.ValidateMechanismProperties(properties)", "AWSSaslMechanism.CreateSpeculativeAuthenticationStep()",
            "AWSSaslMechanism.TryHandleAuthenticationException(nextStep)",
            "AWSFirstSaslStep.Execute(conversation)", "AWSFirstSaslStep.Execute(bytesReceivedFromServer)",
            "AWSFirstSaslStep.ExecuteAsync(conversation)", "AWSFirstSaslStep.ExecuteAsync(bytesReceivedFromServer)",
            "AWSLastSaslStep.Execute(conversation)", "AWSLastSaslStep.Execute(bytesReceivedFromServer)",
            "AWSLastSaslStep.ExecuteAsync(conversation)", "AWSLastSaslStep.ExecuteAsync(bytesReceivedFromServer)"
        };

        // the nullable tuple elements of Task<(byte[]? BytesToSendToServer, ISaslStep? NextStep)> (the sync value-tuple result
        // is not a sweep position; Task2_pins checks its elements)
        private static readonly string[] __task2NullableNested =
        {
            "AWSFirstSaslStep.ExecuteAsync() nested Byte[] is Nullable", "AWSFirstSaslStep.ExecuteAsync() nested ISaslStep is Nullable",
            "AWSLastSaslStep.ExecuteAsync() nested Byte[] is Nullable", "AWSLastSaslStep.ExecuteAsync() nested ISaslStep is Nullable"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(__task2Types, __task2Nullable, failures);

            failures.Should().BeEquivalentTo(__task2NullableNested);
            __task2Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task2Nullable.Contains(key)).Should().HaveCount(__task2Nullable.Length);
            visited.Should().HaveCount(66); // every reference position of the 4 types (independent of the annotations): 33 + 11 + 20 + 2
        }

        [Fact]
        public void Task2_pins()
        {
            var mechanism = typeof(AWSSaslMechanism);
            foreach (var create in Methods(mechanism, "Create"))
            {
                AssertParameters(create);
                Return(create).ReadState.Should().Be(NullabilityState.NotNull);
            }

            var createAwsCredentials = Methods(mechanism, "CreateAwsCredentialsFromMongoCredentials").Single(); // A3
            AssertParameters(createAwsCredentials, "username", "password", "properties");
            Return(createAwsCredentials).ReadState.Should().Be(NullabilityState.Nullable);
            GenericArgumentStates(Param(createAwsCredentials, "properties")).Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.NotNull);
            var extractSessionToken = Methods(mechanism, "ExtractSessionTokenFromMechanismProperties").Single();
            AssertParameters(extractSessionToken, "properties");
            Return(extractSessionToken).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(mechanism, "ValidateMechanismProperties").Single(), "properties");
            AssertParameters(mechanism.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single());

            Return(Methods(mechanism, "CreateSpeculativeAuthenticationStep").Single()).ReadState.Should().Be(NullabilityState.Nullable);
            AssertParameters(Methods(mechanism, "Initialize").Single());
            Return(Methods(mechanism, "Initialize").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            var tryHandle = Methods(mechanism, "TryHandleAuthenticationException").Single();
            AssertParameters(tryHandle, "nextStep");
            FlowAttributes(tryHandle.GetParameters().Single(p => p.Name == "nextStep")).Should().Equal("NotNullWhenAttribute(True)"); // A1

            // A4: the 1g ISaslStep shapes, sync and async annotated identically
            foreach (var step in new[] { typeof(AWSFirstSaslStep), typeof(AWSLastSaslStep) })
            {
                var execute = Methods(step, "Execute").Single();
                var executeAsync = Methods(step, "ExecuteAsync").Single();
                AssertParameters(execute, "conversation", "bytesReceivedFromServer");
                AssertParameters(executeAsync, "conversation", "bytesReceivedFromServer");
                GenericArgumentStates(Return(execute)).Should().Equal(NullabilityState.Nullable, NullabilityState.Nullable);
                Return(executeAsync).ReadState.Should().Be(NullabilityState.NotNull);
                GenericArgumentStates(Return(executeAsync)).Should().Equal(NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.Nullable);
                AssertParameters(step.GetConstructors().Single());
            }

            var lastStep = typeof(AWSLastSaslStep);
            AssertParameters(Methods(lastStep, "ParseServerResponse").Single()); // the outs serverNonce and host are NotNull too
            AssertParameters(Methods(lastStep, "PreparePayload").Single());
            Return(Methods(lastStep, "PreparePayload").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            var addAwsAuthentication = Methods(typeof(MongoDB.Driver.Authentication.AWS.ExtensionManagerExtensions), "AddAWSAuthentication").Single();
            AssertParameters(addAwsAuthentication);
            Return(addAwsAuthentication).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task2_interface_parity()
        {
            AssertInterfaceParity(typeof(AWSSaslMechanism), typeof(ISaslMechanism));
            AssertInterfaceParity(typeof(AWSFirstSaslStep), typeof(ISaslStep));
            AssertInterfaceParity(typeof(AWSLastSaslStep), typeof(ISaslStep));
        }

        private static readonly ConnectionId __connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));

        private static SaslContext CreateSaslContext(MongoIdentity identity, string mechanism = AWSSaslMechanism.MechanismName) =>
            new SaslContext
            {
                Identity = identity,
                IdentityEvidence = new PasswordEvidence("secret"),
                Mechanism = mechanism
            };

        private static AWSCredentials InvokeCreateAwsCredentialsFromMongoCredentials(string username, string password, IEnumerable<KeyValuePair<string, object>> properties)
        {
            var method = Methods(typeof(AWSSaslMechanism), "CreateAwsCredentialsFromMongoCredentials").Single();
            try
            {
                return (AWSCredentials)method.Invoke(null, new object[] { username, password, properties });
            }
            catch (TargetInvocationException ex)
            {
                throw ex.InnerException;
            }
        }

        [Fact]
        public void AWSSaslMechanism_does_not_speculate_or_handle_authentication_exceptions()
        {
            var subject = AWSSaslMechanism.Create(CreateSaslContext(new MongoExternalIdentity("access")));
            var description = new ConnectionDescription(__connectionId, new HelloResult(new BsonDocument { { "ok", 1 }, { "maxWireVersion", MongoDB.Driver.Core.Misc.WireVersion.Server47 } }));
            using var conversation = new SaslConversation(__connectionId, __connectionId.ServerId.EndPoint);
            var step = subject.Initialize(conversation, description);

            step.Should().BeOfType<AWSFirstSaslStep>();
            subject.CreateSpeculativeAuthenticationStep().Should().BeNull();
            subject.TryHandleAuthenticationException(new MongoException("failed"), step, conversation, description, out var nextStep).Should().BeFalse();
            nextStep.Should().BeNull();
            subject.DatabaseName.Should().Be("$external");
            subject.Name.Should().Be("MONGODB-AWS");
        }

        [Fact]
        public void AWSSaslMechanism_Create_rejects_a_non_external_source_and_another_mechanism()
        {
            var sourceException = Record.Exception(() => AWSSaslMechanism.Create(CreateSaslContext(new MongoInternalIdentity("admin", "access"))));
            sourceException.Should().BeOfType<ArgumentException>().Which.ParamName.Should().Be("Source");

            var mechanismException = Record.Exception(() => AWSSaslMechanism.Create(CreateSaslContext(new MongoExternalIdentity("access"), mechanism: "PLAIN")));
            mechanismException.Should().BeOfType<InvalidOperationException>();
        }

        [Fact]
        public void CreateAwsCredentialsFromMongoCredentials_returns_null_only_without_any_explicit_credentials()
        {
            InvokeCreateAwsCredentialsFromMongoCredentials(null, null, null).Should().BeNull(); // the fallback chain is used
            Record.Exception(() => InvokeCreateAwsCredentialsFromMongoCredentials("u", null, null)).Should().BeOfType<InvalidOperationException>();
            Record.Exception(() => InvokeCreateAwsCredentialsFromMongoCredentials(null, "p", null)).Should().BeOfType<InvalidOperationException>();
            var tokenOnly = new[] { new KeyValuePair<string, object>("AWS_SESSION_TOKEN", "token") };
            Record.Exception(() => InvokeCreateAwsCredentialsFromMongoCredentials(null, null, tokenOnly)).Should().BeOfType<InvalidOperationException>();
            var unknown = new[] { new KeyValuePair<string, object>("UNKNOWN", "x") };
            Record.Exception(() => InvokeCreateAwsCredentialsFromMongoCredentials("u", "p", unknown)).Should().BeOfType<ArgumentException>();

            var credentials = InvokeCreateAwsCredentialsFromMongoCredentials("u", "p", tokenOnly);
            credentials.AccessKeyId.Should().Be("u");
            credentials.SecretAccessKey.Should().Be("p");
            credentials.SessionToken.Should().Be("token");
            InvokeCreateAwsCredentialsFromMongoCredentials("u", "p", null).SessionToken.Should().BeNull();
        }

        [Fact]
        public async Task AWSFirstSaslStep_ignores_its_inputs_and_returns_the_client_first_message_and_the_last_step()
        {
            var subject = new AWSFirstSaslStep(new AWSInstanceCredentialsSource(new AWSCredentials("a", "s", null)), RandomByteGenerator.Instance, SystemClock.Instance);

            foreach (var result in new[] { subject.Execute(null, null, CancellationToken.None), await subject.ExecuteAsync(null, null, CancellationToken.None) })
            {
                var document = BsonSerializer.Deserialize<BsonDocument>(result.BytesToSendToServer);
                document["r"].AsByteArray.Should().HaveCount(AWSSaslMechanism.ClientNonceLength);
                document["p"].AsInt32.Should().Be('n');
                result.NextStep.Should().BeOfType<AWSLastSaslStep>();
            }
        }

        [Fact]
        public async Task AWSLastSaslStep_validates_the_server_response_and_ends_the_conversation()
        {
            var nonce = RandomByteGenerator.Instance.Generate(AWSSaslMechanism.ClientNonceLength);
            var subject = new AWSLastSaslStep(nonce, new AWSInstanceCredentialsSource(new AWSCredentials("a", "s", null)), SystemClock.Instance);
            using var conversation = new SaslConversation(__connectionId, __connectionId.ServerId.EndPoint);
            var serverNonce = nonce.Concat(RandomByteGenerator.Instance.Generate(AWSSaslMechanism.ClientNonceLength)).ToArray();

            var unexpected = new BsonDocument { { "s", serverNonce }, { "h", "sts.amazonaws.com" }, { "x", 1 } }.ToBson();
            Record.Exception(() => subject.Execute(conversation, unexpected, CancellationToken.None)).Should().BeOfType<MongoAuthenticationException>();
            (await Record.ExceptionAsync(() => subject.ExecuteAsync(conversation, unexpected, CancellationToken.None))).Should().BeOfType<MongoAuthenticationException>();

            var valid = new BsonDocument { { "s", serverNonce }, { "h", "sts.amazonaws.com" } }.ToBson();
            foreach (var result in new[] { subject.Execute(conversation, valid, CancellationToken.None), await subject.ExecuteAsync(conversation, valid, CancellationToken.None) })
            {
                var document = BsonSerializer.Deserialize<BsonDocument>(result.BytesToSendToServer);
                document.Names.Should().Equal("a", "d"); // no "t" without a session token
                result.NextStep.Should().BeNull();
            }
        }

        [Fact]
        public void AddAWSAuthentication_registers_the_mechanism_and_the_kms_provider_and_returns_the_same_manager()
        {
            var extensionManager = new ExtensionManager(); // a fresh instance, not MongoClientSettings.Extensions

            extensionManager.AddAWSAuthentication().Should().BeSameAs(extensionManager);
            extensionManager.SaslMechanisms.TryCreate(CreateSaslContext(new MongoExternalIdentity("access")), out var saslMechanism).Should().BeTrue();
            saslMechanism.Should().BeOfType<AWSSaslMechanism>();
            extensionManager.KmsProviders.TryCreate(AWSKmsProvider.ProviderName, out var kmsProvider).Should().BeTrue();
            kmsProvider.Should().BeSameAs(AWSKmsProvider.Instance);
        }
    }
}
#endif
