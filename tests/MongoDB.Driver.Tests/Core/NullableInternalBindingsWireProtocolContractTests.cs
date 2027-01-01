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
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Core.Bindings;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using MongoDB.Driver.Core.WireProtocol;
using MongoDB.Driver.Core.WireProtocol.Messages;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders.BinaryEncoders;
using Moq;
using Xunit;

namespace MongoDB.Driver.Tests.Core
{
    // Contract tests for the nullable rollout of the Driver's internal Core/Bindings and Core/WireProtocol types
    // (Pass 2d): annotations that encode a deliberate decision must be visible through reflection. Every type here is
    // internal (reached through the test project's InternalsVisibleTo, or through BindingFlags.NonPublic for private
    // members). These tests never connect to a server, never open a socket, a connection or a channel, and register
    // nothing globally.
    public class NullableInternalBindingsWireProtocolContractTests
    {
        private static readonly NullabilityInfoContext s_context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, string name) =>
            s_context.Create(method.GetParameters().Single(p => p.Name == name));

        private static NullabilityInfo Return(MethodInfo method) =>
            s_context.Create(method.ReturnParameter);

        private static NullabilityInfo Property(Type type, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(property);
        }

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return s_context.Create(field);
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
                s_context.Create(parameter).ReadState.Should().Be(expected, $"{method.DeclaringType.Name}.{method.Name} parameter {parameter.Name}");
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

        private static byte NullableFlag(FieldInfo field, int position) =>
            NullableFlag(field.CustomAttributes, field, position);

        private static byte NullableFlag(PropertyInfo property, int position) =>
            NullableFlag(property.CustomAttributes, property, position);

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
        // "Type.Method(parameter)", "Type.Method()" (return); the methods named "Type.Method" in arityKeyed (overloads whose
        // positions differ) are keyed "Type.Method/N(parameter)" and "Type.Method/N()", N being the parameter count
        private static List<string> SweepAll(IEnumerable<Type> types, string[] nullable, ICollection<string> failures, string[] arityKeyed = null)
        {
            var visited = new List<string>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static bool IsGenerated(MemberInfo m) => m.Name.StartsWith("<") || m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false);
            static bool IsValueByRef(ParameterInfo p) => p.ParameterType.IsByRef && p.ParameterType.GetElementType().IsValueType;
            foreach (var type in types)
            {
                foreach (var property in type.GetProperties(flags).Where(p => !IsGenerated(p)))
                {
                    CheckPosition(s_context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable, checkWriteState: property.SetMethod != null);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum && !IsGenerated(f)))
                {
                    CheckPosition(s_context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable);
                }

                var methods = type.GetMethods(flags).Where(m => !IsGenerated(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(flags).Where(c => !IsGenerated(c))))
                {
                    var name = arityKeyed != null && arityKeyed.Contains($"{type.Name}.{method.Name}") ? $"{method.Name}/{method.GetParameters().Length}" : method.Name;
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(s_context.Create(methodInfo.ReturnParameter), $"{type.Name}.{name}()", visited, failures, nullable);
                    }

                    foreach (var parameter in method.GetParameters().Where(p => !IsValueByRef(p)))
                    {
                        CheckPosition(s_context.Create(parameter), $"{type.Name}.{name}({parameter.Name})", visited, failures, nullable);
                    }
                }
            }

            return visited;
        }

        // The implementer's members carry the interface's nullability, nested type arguments included (tuple elements of a
        // value-tuple result too) and the flow attributes (CS8764-CS8767/CS8633 otherwise). The widened parameters, keyed
        // "Method(parameter)", are the deliberate exceptions: Nullable on the implementer and NotNull on the interface (the
        // compiler accepts the wider parameter).
        private static void AssertInterfaceParity(Type implementer, Type @interface, params string[] widenedParameters)
        {
            var map = implementer.GetInterfaceMap(@interface);
            map.InterfaceMethods.Should().NotBeEmpty();
            var widenedSeen = new List<string>();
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

                    if (widenedParameters.Contains($"{interfaceMethod.Name}({interfaceParameters[j].Name})"))
                    {
                        widenedSeen.Add($"{interfaceMethod.Name}({interfaceParameters[j].Name})");
                        s_context.Create(targetParameters[j]).ReadState.Should().Be(NullabilityState.Nullable, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} (widened)");
                        s_context.Create(interfaceParameters[j]).ReadState.Should().Be(NullabilityState.NotNull, $"{@interface.Name}.{interfaceMethod.Name} parameter {interfaceParameters[j].Name} (widened)");
                        continue;
                    }

                    s_context.Create(targetParameters[j]).ReadState.Should().Be(s_context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
                }
            }

            widenedSeen.Should().BeEquivalentTo(widenedParameters, $"every widened parameter of {implementer.Name} vs {@interface.Name} should exist");
        }

        private static Type Nested(Type type, string name)
        {
            var nested = type.GetNestedType(name, BindingFlags.NonPublic);
            nested.Should().NotBeNull($"{type.Name}.{name} should exist");
            return nested;
        }

        // ---- Task 1: wire message model and encoder contracts ----

        // every type declared in the 17 Task 1 files (CommandMessageSection.cs declares PayloadType and the eight section
        // types; MessageEncoderSettings.cs also declares MessageEncoderSettingsName)
        private static Type[] Task1Types() => new[]
        {
            typeof(CommandResponseHandling), typeof(CursorBatch<>), typeof(MongoDBMessage), typeof(CommandMessage),
            typeof(PayloadType), typeof(CommandMessageSection), typeof(Type0CommandMessageSection), typeof(Type0CommandMessageSection<>),
            typeof(BatchableCommandMessageSection), typeof(Type1CommandMessageSection), typeof(Type1CommandMessageSection<>),
            typeof(ClientBulkWriteOpsCommandMessageSection), typeof(RequestCommandMessage), typeof(ResponseCommandMessage),
            typeof(CompressedMessage), typeof(CommandMessageDisposer), typeof(IEncodableMessage), typeof(IMessageEncoder),
            typeof(IMessageEncoderFactory), typeof(IMessageEncoderPostProcessor), typeof(ICommandMessageSectionFormatter<>),
            typeof(MessageEncoderSettingsName), typeof(MessageEncoderSettings), typeof(Opcode), typeof(OpMsgFlags)
        };

        // the nullable reference positions (D6): a type-0 section carries a database namespace and a session id only on
        // requests (replies and the decrypted reply have neither); most request creators set no post-write action; the read
        // side of a compressed message has no original message stream; a cursor batch has a post-batch resume token only
        // for change streams; default(CommandMessageDisposer) has no message
        private static readonly string[] s_task1Nullable =
        {
            "CursorBatch`1._postBatchResumeToken", "CursorBatch`1.PostBatchResumeToken", "CursorBatch`1..ctor(postBatchResumeToken)",
            "Type0CommandMessageSection.DatabaseNamespace", "Type0CommandMessageSection.SessionId",
            "Type0CommandMessageSection..ctor(databaseNamespace)", "Type0CommandMessageSection..ctor(sessionId)",
            "Type0CommandMessageSection`1..ctor(databaseNamespace)", "Type0CommandMessageSection`1..ctor(sessionId)",
            "RequestCommandMessage.PostWriteAction",
            "CompressedMessage._originalMessageStream", "CompressedMessage.OriginalMessageStream", "CompressedMessage..ctor(originalMessageStream)",
            "CommandMessageDisposer._message", "CommandMessageDisposer..ctor(message)"
        };

        // nested nullable positions: the client bulk write ids map stores SetDocumentIdIfMissing's object? result (D6), and
        // the message encoder settings values are object? (D7)
        private static readonly string[] s_task1NullableNested =
        {
            "ClientBulkWriteOpsCommandMessageSection.IdsMap nested Object is Nullable",
            "ClientBulkWriteOpsCommandMessageSection..ctor(idsMap) nested Object is Nullable",
            "MessageEncoderSettings._settings nested Object is Nullable",
            "MessageEncoderSettings.GetEnumerator() nested Object is Nullable"
        };

        [Fact]
        public void Task1_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task1Types(), s_task1Nullable, failures);

            failures.Should().BeEquivalentTo(s_task1NullableNested);
            s_task1Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task1Nullable.Contains(key)).Should().HaveCount(s_task1Nullable.Length);
            visited.Should().HaveCount(91); // every reference position of the 25 types (independent of the annotations), counted by hand:
            // CursorBatch 7, MongoDBMessage 2, CommandMessage 6, Type0CommandMessageSection 8, Type0CommandMessageSection`1 4,
            // BatchableCommandMessageSection 2, Type1CommandMessageSection 8, Type1CommandMessageSection`1 7,
            // ClientBulkWriteOpsCommandMessageSection 4, RequestCommandMessage 2, ResponseCommandMessage 1, CompressedMessage 8,
            // CommandMessageDisposer 5, IEncodableMessage 2, IMessageEncoder 2, IMessageEncoderFactory 2,
            // ICommandMessageSectionFormatter 1, MessageEncoderSettingsName 13, MessageEncoderSettings 7; the four enums,
            // CommandMessageSection and IMessageEncoderPostProcessor 0
        }

        [Fact]
        public void Task1_pins()
        {
            // D6: the type-0 section's database namespace and session id are optional on both constructors; the document and
            // its serializer are guarded
            foreach (var type in new[] { typeof(Type0CommandMessageSection), typeof(Type0CommandMessageSection<>) })
            {
                AssertParameters(type.GetConstructors().Single(), "databaseNamespace", "sessionId");
            }

            Property(typeof(Type0CommandMessageSection), "DatabaseNamespace").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(Type0CommandMessageSection), "SessionId").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(Type0CommandMessageSection), "Document").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(Type0CommandMessageSection), "DocumentSerializer").ReadState.Should().Be(NullabilityState.NotNull);

            // D10: TDocument stays unconstrained and Document bare (raw flag: not annotated, no '?')
            var type0Document = typeof(Type0CommandMessageSection<>).GetProperty("Document", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            NullableFlag(type0Document, 0).Should().Be(1);
            typeof(Type0CommandMessageSection<>).GetGenericArguments().Single().GenericParameterAttributes.Should().Be(GenericParameterAttributes.None);

            // the batchable sections are guarded; Type1CommandMessageSection<TDocument> keeps its non-null class constraint
            AssertParameters(typeof(BatchableCommandMessageSection).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single());
            AssertParameters(typeof(Type1CommandMessageSection).GetConstructors().Single());
            AssertParameters(typeof(Type1CommandMessageSection<>).GetConstructors().Single());
            var type1Parameter = typeof(Type1CommandMessageSection<>).GetGenericArguments().Single();
            type1Parameter.GenericParameterAttributes.Should().Be(GenericParameterAttributes.ReferenceTypeConstraint);
            NullableFlag(type1Parameter.CustomAttributes, type1Parameter, 0).Should().Be(1);

            // D6: the client bulk write ids map values are object? (SetDocumentIdIfMissing's result)
            GenericArgumentStates(Property(typeof(ClientBulkWriteOpsCommandMessageSection), "IdsMap")).Should().Equal(NullabilityState.NotNull, NullabilityState.Nullable);
            GenericArgumentStates(Param(typeof(ClientBulkWriteOpsCommandMessageSection).GetConstructors().Single(), "idsMap")).Should().Equal(NullabilityState.NotNull, NullabilityState.Nullable);

            // D6: the post-write action (read with ?.Invoke by the encoder), the compressed message's original stream (null on
            // the read side), the post-batch resume token and the disposer's message
            Property(typeof(RequestCommandMessage), "PostWriteAction").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(RequestCommandMessage), "PostWriteAction").WriteState.Should().Be(NullabilityState.Nullable);
            AssertParameters(typeof(RequestCommandMessage).GetConstructors().Single());
            AssertParameters(typeof(ResponseCommandMessage).GetConstructors().Single());
            AssertParameters(typeof(CompressedMessage).GetConstructors().Single(), "originalMessageStream");
            Property(typeof(CompressedMessage), "OriginalMessageStream").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(CompressedMessage), "OriginalMessage").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(CursorBatch<>).GetConstructors().Single(c => c.GetParameters().Length == 3), "postBatchResumeToken");
            AssertParameters(typeof(CursorBatch<>).GetConstructors().Single(c => c.GetParameters().Length == 2));
            Property(typeof(CursorBatch<>), "PostBatchResumeToken").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(CursorBatch<>), "Documents").ReadState.Should().Be(NullabilityState.NotNull);
            var cursorBatchDocuments = typeof(CursorBatch<>).GetProperty("Documents", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            NullableFlag(cursorBatchDocuments, 1).Should().Be(1); // the bare TDocument element
            AssertParameters(typeof(CommandMessageDisposer).GetConstructors().Single(), "message");
            Field(typeof(CommandMessageDisposer), "_message").ReadState.Should().Be(NullabilityState.Nullable);

            // the encoder contracts are non-null in and out
            Return(Methods(typeof(IMessageEncoder), "ReadMessage").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(IMessageEncoder), "WriteMessage").Single());
            Return(Methods(typeof(IMessageEncoderFactory), "GetCommandMessageEncoder").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IMessageEncoderFactory), "GetCompressedMessageEncoder").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IEncodableMessage), "GetEncoder").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(Methods(typeof(ICommandMessageSectionFormatter<>), "FormatSection").Single());

            // D7: the settings values are object?; Add<T> and GetOrDefault<T> stay unconstrained with bare T (raw flags)
            GenericArgumentStates(Field(typeof(MessageEncoderSettings), "_settings")).Should().Equal(NullabilityState.NotNull, NullabilityState.Nullable);
            GenericArgumentStates(Return(Methods(typeof(MessageEncoderSettings), "GetEnumerator").Single(m => m.IsPublic)))
                .Should().Equal(NullabilityState.NotNull, NullabilityState.NotNull, NullabilityState.Nullable);
            var add = Methods(typeof(MessageEncoderSettings), "Add").Single();
            add.GetGenericArguments().Single().GenericParameterAttributes.Should().Be(GenericParameterAttributes.None);
            NullableFlag(add.GetParameters().Single(p => p.Name == "value"), 0).Should().Be(1);
            AssertParameters(add);
            Return(add).ReadState.Should().Be(NullabilityState.NotNull);
            var getOrDefault = Methods(typeof(MessageEncoderSettings), "GetOrDefault").Single();
            getOrDefault.GetGenericArguments().Single().GenericParameterAttributes.Should().Be(GenericParameterAttributes.None);
            NullableFlag(getOrDefault.ReturnParameter, 0).Should().Be(1);
            NullableFlag(getOrDefault.GetParameters().Single(p => p.Name == "defaultValue"), 0).Should().Be(1);
            AssertParameters(getOrDefault);
            Return(Methods(typeof(MessageEncoderSettings), "Clone").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(MessageEncoderSettingsName), "BinaryDocumentFieldEncryptor").ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void Task1_interface_parity()
        {
            AssertInterfaceParity(typeof(MongoDBMessage), typeof(IEncodableMessage));
            AssertInterfaceParity(typeof(CommandMessage), typeof(IEncodableMessage));
            AssertInterfaceParity(typeof(CompressedMessage), typeof(IEncodableMessage));
            AssertInterfaceParity(typeof(CommandMessageDisposer), typeof(IDisposable));
        }

        [Fact]
        public void Type0CommandMessageSection_without_a_database_namespace_or_session_id_and_with_a_null_document()
        {
            var section = new Type0CommandMessageSection<BsonDocument>(new BsonDocument("ping", 1), BsonDocumentSerializer.Instance);

            section.DatabaseNamespace.Should().BeNull();
            section.SessionId.Should().BeNull();
            section.TransactionNumber.Should().NotHaveValue();
            ((Type0CommandMessageSection)section).Document.Should().BeSameAs(section.Document);

            var exception = Record.Exception(() => new Type0CommandMessageSection<BsonDocument>(null, BsonDocumentSerializer.Instance));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("document");
        }

        [Fact]
        public void RequestCommandMessage_has_no_post_write_action_unless_set_and_CompressedMessage_accepts_a_null_original_stream()
        {
            var message = new RequestCommandMessage(1, new[] { new Type0CommandMessageSection<BsonDocument>(new BsonDocument("ping", 1), BsonDocumentSerializer.Instance) }, moreToCome: false);

            message.PostWriteAction.Should().BeNull();
            message.MayBeCompressed.Should().BeTrue();

            var compressedMessage = new CompressedMessage(message, null, CompressorType.Zlib);
            compressedMessage.OriginalMessageStream.Should().BeNull();
            compressedMessage.OriginalMessage.Should().BeSameAs(message);
            compressedMessage.CompressorType.Should().Be(CompressorType.Zlib);
        }

        [Fact]
        public void CursorBatch_without_a_post_batch_resume_token_and_CommandMessageDisposer_without_a_message()
        {
            var documents = new List<BsonDocument>();
            var batch = new CursorBatch<BsonDocument>(0, documents);

            batch.PostBatchResumeToken.Should().BeNull();
            batch.Documents.Should().BeSameAs(documents);
            Record.Exception(() => new CursorBatch<BsonDocument>(0, null)).Should().BeOfType<ArgumentNullException>();

            Record.Exception(() => default(CommandMessageDisposer).Dispose()).Should().BeNull();
            Record.Exception(() => new CommandMessageDisposer(null).Dispose()).Should().BeNull();
        }

        [Fact]
        public void MessageEncoderSettings_returns_null_defaults_and_stores_null_values()
        {
            var settings = new MessageEncoderSettings();
            settings.GetOrDefault<IBinaryCommandFieldEncryptor>(MessageEncoderSettingsName.BinaryDocumentFieldEncryptor, null).Should().BeNull();

            settings.Add<object>("k", null);
            settings.GetOrDefault<object>("k", "d").Should().BeNull();

            var clone = settings.Clone();
            clone.GetOrDefault<object>("k", "d").Should().BeNull();
            clone.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object>("k", null));
        }

        // ---- Task 2: binary encoders, section formatters and CSFLE field cryptors ----

        // every type declared in the 9 Task 2 files (CommandMessageBinaryEncoder.cs also declares the private nested
        // PostProcessor)
        private static Type[] Task2Types() => new[]
        {
            typeof(MessageBinaryEncoderBase), typeof(Type0SectionFormatter), typeof(Type1SectionFormatter),
            typeof(ClientBulkWriteOpsSectionFormatter), typeof(CommandMessageBinaryEncoder),
            Nested(typeof(CommandMessageBinaryEncoder), "PostProcessor"), typeof(CompressedMessageBinaryEncoder),
            typeof(BinaryMessageEncoderFactory), typeof(CommandMessageFieldEncryptor), typeof(CommandMessageFieldDecryptor)
        };

        // the nullable reference positions: D8, the encoder settings (every reader tests them for null; the handshake,
        // heartbeat and getLastError protocols pass none) and the factory's compressor source (null on the send path and in
        // the CSFLE encryptor); D9, the formatter state that Dispose nulls (_nsInfoMemoryStream, _nsInfoWriter) or that
        // FormatSection assigns (_serializerRegistry, _idsMap), and the optional model parts that the Write* helpers test
        private static readonly string[] s_task2Nullable =
        {
            "MessageBinaryEncoderBase._encoderSettings", "MessageBinaryEncoderBase..ctor(encoderSettings)",
            "CommandMessageBinaryEncoder..ctor(encoderSettings)",
            "CompressedMessageBinaryEncoder._encoderSettings", "CompressedMessageBinaryEncoder..ctor(encoderSettings)",
            "BinaryMessageEncoderFactory._compressorSource", "BinaryMessageEncoderFactory._encoderSettings",
            "BinaryMessageEncoderFactory..ctor(encoderSettings)", "BinaryMessageEncoderFactory..ctor(compressorSource)",
            "ClientBulkWriteOpsSectionFormatter._nsInfoMemoryStream", "ClientBulkWriteOpsSectionFormatter._nsInfoWriter",
            "ClientBulkWriteOpsSectionFormatter._serializerRegistry", "ClientBulkWriteOpsSectionFormatter._idsMap",
            "ClientBulkWriteOpsSectionFormatter.WriteArrayFilters(arrayFilters)", "ClientBulkWriteOpsSectionFormatter.WriteCollation(collation)",
            "ClientBulkWriteOpsSectionFormatter.WriteHint(hint)", "ClientBulkWriteOpsSectionFormatter.WriteSort(sortDefinition)"
        };

        // nested nullable position: the formatter's ids map stores SetDocumentIdIfMissing's object? result (D6)
        private static readonly string[] s_task2NullableNested =
        {
            "ClientBulkWriteOpsSectionFormatter._idsMap nested Object is Nullable"
        };

        [Fact]
        public void Task2_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task2Types(), s_task2Nullable, failures);

            failures.Should().BeEquivalentTo(s_task2NullableNested);
            s_task2Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task2Nullable.Contains(key)).Should().HaveCount(s_task2Nullable.Length);
            visited.Should().HaveCount(137); // every reference position of the 10 types (independent of the annotations), counted by hand:
            // MessageBinaryEncoderBase 7, Type0SectionFormatter 2, Type1SectionFormatter 2, ClientBulkWriteOpsSectionFormatter 43
            // (the two WriteUpdate overloads share their keys), CommandMessageBinaryEncoder 23, PostProcessor 4,
            // CompressedMessageBinaryEncoder 9, BinaryMessageEncoderFactory 8, CommandMessageFieldEncryptor 28,
            // CommandMessageFieldDecryptor 11
        }

        [Fact]
        public void Task2_pins()
        {
            // D8: the encoder settings are optional on every encoder and on the factory; the stream is guarded, and so is the
            // compressed encoder's compressor source, while the factory's source is optional (null on the send path and in the
            // CSFLE encryptor, which only request the command encoder)
            AssertParameters(typeof(MessageBinaryEncoderBase).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(), "encoderSettings");
            AssertParameters(typeof(CommandMessageBinaryEncoder).GetConstructors().Single(), "encoderSettings");
            AssertParameters(typeof(CompressedMessageBinaryEncoder).GetConstructors().Single(), "encoderSettings");
            AssertParameters(typeof(BinaryMessageEncoderFactory).GetConstructors().Single(), "encoderSettings", "compressorSource");
            Field(typeof(MessageBinaryEncoderBase), "_encoderSettings").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(CompressedMessageBinaryEncoder), "_encoderSettings").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(CompressedMessageBinaryEncoder), "_compressorSource").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(BinaryMessageEncoderFactory), "_encoderSettings").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(BinaryMessageEncoderFactory), "_compressorSource").ReadState.Should().Be(NullabilityState.Nullable);

            // the encoders read and write non-null messages
            foreach (var type in new[] { typeof(CommandMessageBinaryEncoder), typeof(CompressedMessageBinaryEncoder) })
            {
                Return(Methods(type, "ReadMessage").Single()).ReadState.Should().Be(NullabilityState.NotNull);
                AssertParameters(Methods(type, "WriteMessage").Single());
            }

            // D9: Dispose nulls the nsInfo stream and writer; FormatSection assigns the serializer registry and the ids map,
            // which the IBulkWriteModelRenderer callbacks (invoked by model.Render from inside FormatSection) read
            foreach (var name in new[] { "_nsInfoMemoryStream", "_nsInfoWriter", "_serializerRegistry", "_idsMap" })
            {
                Field(typeof(ClientBulkWriteOpsSectionFormatter), name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            GenericArgumentStates(Field(typeof(ClientBulkWriteOpsSectionFormatter), "_idsMap")).Should().Equal(NullabilityState.NotNull, NullabilityState.Nullable);

            // D9 (P3): the four Write* helpers test the optional model part they write
            AssertParameters(Methods(typeof(ClientBulkWriteOpsSectionFormatter), "WriteHint").Single(), "hint");
            AssertParameters(Methods(typeof(ClientBulkWriteOpsSectionFormatter), "WriteCollation").Single(), "collation");
            AssertParameters(Methods(typeof(ClientBulkWriteOpsSectionFormatter), "WriteSort").Single(), "sortDefinition");
            AssertParameters(Methods(typeof(ClientBulkWriteOpsSectionFormatter), "WriteArrayFilters").Single(), "arrayFilters");

            // the field cryptors: an encryptor exists only when the MessageEncoderSettings carry one, so its settings are
            // required (CommandWireProtocol creates it only then); the decryptor's collaborator is non-null
            AssertParameters(typeof(CommandMessageFieldEncryptor).GetConstructors().Single());
            Field(typeof(CommandMessageFieldEncryptor), "_messageEncoderSettings").ReadState.Should().Be(NullabilityState.NotNull);
            AssertParameters(typeof(CommandMessageFieldDecryptor).GetConstructors().Single());
            Return(Methods(typeof(CommandMessageFieldEncryptor), "EncryptFields").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(Methods(typeof(CommandMessageFieldEncryptor), "EncryptFieldsAsync").Single())).Should().Equal(NullabilityState.NotNull);
            Return(Methods(typeof(CommandMessageFieldDecryptor), "DecryptFields").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            GenericArgumentStates(Return(Methods(typeof(CommandMessageFieldDecryptor), "DecryptFieldsAsync").Single())).Should().Equal(NullabilityState.NotNull);
        }

        [Fact]
        public void Task2_interface_parity()
        {
            AssertInterfaceParity(typeof(CommandMessageBinaryEncoder), typeof(IMessageEncoder));
            AssertInterfaceParity(typeof(CompressedMessageBinaryEncoder), typeof(IMessageEncoder));
            AssertInterfaceParity(typeof(BinaryMessageEncoderFactory), typeof(IMessageEncoderFactory));
            AssertInterfaceParity(typeof(ClientBulkWriteOpsSectionFormatter), typeof(IBulkWriteModelRenderer));
            AssertInterfaceParity(typeof(ClientBulkWriteOpsSectionFormatter), typeof(IDisposable));
            AssertInterfaceParity(Nested(typeof(CommandMessageBinaryEncoder), "PostProcessor"), typeof(IMessageEncoderPostProcessor));

            // ICommandMessageSectionFormatter<TSection> substitutes an unconstrained type parameter, which reflection reads as
            // Nullable or Unknown on the constructed interface whatever the annotations, so the three formatters are pinned
            // directly: each implements the interface with a non-null section type and takes non-null arguments (the
            // zero-warning build rules out CS8767)
            foreach (var (formatter, section) in new[]
            {
                (typeof(Type0SectionFormatter), typeof(Type0CommandMessageSection)),
                (typeof(Type1SectionFormatter), typeof(Type1CommandMessageSection)),
                (typeof(ClientBulkWriteOpsSectionFormatter), typeof(ClientBulkWriteOpsCommandMessageSection))
            })
            {
                formatter.GetInterfaces().Should().Contain(typeof(ICommandMessageSectionFormatter<>).MakeGenericType(section));
                AssertParameters(Methods(formatter, "FormatSection").Single());
            }
        }

        [Fact]
        public void BinaryMessageEncoderFactory_without_settings_round_trips_a_command_message_and_rejects_a_missing_compressor_source()
        {
            var document = new BsonDocument { { "ping", 1 }, { "$db", "admin" } };
            var request = new RequestCommandMessage(1, new[] { new Type0CommandMessageSection<BsonDocument>(document, BsonDocumentSerializer.Instance) }, moreToCome: false);
            using var stream = new MemoryStream();

            new BinaryMessageEncoderFactory(stream, null).GetCommandMessageEncoder().WriteMessage(request);
            stream.Position = 0;
            var message = (ResponseCommandMessage)new BinaryMessageEncoderFactory(stream, null).GetCommandMessageEncoder().ReadMessage();
            using var disposer = new CommandMessageDisposer(message);

            message.RequestId.Should().Be(1);
            message.ResponseTo.Should().Be(0);
            message.MoreToCome.Should().BeFalse();
            var section = message.Sections.Should().ContainSingle().Which.Should().BeOfType<Type0CommandMessageSection<RawBsonDocument>>().Subject;
            section.Document.Equals(document).Should().BeTrue();
            stream.Position.Should().Be(stream.Length);

            // D8: a factory without a compressor source cannot create the compressed encoder (the null-source creators only
            // request the command encoder)
            var exception = Record.Exception(() => new BinaryMessageEncoderFactory(stream, null).GetCompressedMessageEncoder());
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("compressorSource");
        }

        [Fact]
        public void ClientBulkWriteOpsSectionFormatter_without_a_size_limit_can_be_disposed_twice()
        {
            var formatter = new ClientBulkWriteOpsSectionFormatter(null);

            formatter.Dispose();
            Record.Exception(() => formatter.Dispose()).Should().BeNull();
        }

        [Fact]
        public async Task CommandMessageFieldDecryptor_replaces_the_reply_document_with_the_decrypted_bytes()
        {
            var encryptedBytes = new BsonDocument("encrypted", 1).ToBson();
            var decryptedBytes = new BsonDocument("ok", 1).ToBson();
            var documentFieldDecryptor = new Mock<IBinaryDocumentFieldDecryptor>();
            documentFieldDecryptor.Setup(d => d.DecryptFields(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).Returns(decryptedBytes);
            documentFieldDecryptor.Setup(d => d.DecryptFieldsAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(decryptedBytes);
            using var encryptedDocument = new RawBsonDocument(encryptedBytes);
            var encryptedMessage = new ResponseCommandMessage(2, 1, new[] { new Type0CommandMessageSection<RawBsonDocument>(encryptedDocument, RawBsonDocumentSerializer.Instance) }, moreToCome: false);
            var messageFieldDecryptor = new CommandMessageFieldDecryptor(documentFieldDecryptor.Object);

            var decryptedMessages = new[]
            {
                messageFieldDecryptor.DecryptFields(encryptedMessage, CancellationToken.None),
                await messageFieldDecryptor.DecryptFieldsAsync(encryptedMessage, CancellationToken.None)
            };

            foreach (var decryptedMessage in decryptedMessages)
            {
                using var disposer = new CommandMessageDisposer(decryptedMessage);
                decryptedMessage.RequestId.Should().Be(2);
                decryptedMessage.ResponseTo.Should().Be(1);
                decryptedMessage.MoreToCome.Should().BeFalse();
                var section = decryptedMessage.Sections.Should().ContainSingle().Which.Should().BeOfType<Type0CommandMessageSection<RawBsonDocument>>().Subject;
                section.DatabaseNamespace.Should().BeNull();
                section.SessionId.Should().BeNull();
                var slice = section.Document.Slice;
                var bytes = new byte[slice.Length];
                slice.GetBytes(0, bytes, 0, bytes.Length);
                bytes.Should().Equal(decryptedBytes);
            }

            documentFieldDecryptor.Verify(d => d.DecryptFields(It.Is<byte[]>(b => b.SequenceEqual(encryptedBytes)), CancellationToken.None), Times.Once);
            documentFieldDecryptor.Verify(d => d.DecryptFieldsAsync(It.Is<byte[]>(b => b.SequenceEqual(encryptedBytes)), CancellationToken.None), Times.Once);
        }

        // ---- Task 3: command wire protocol and channel contracts ----

        // every type declared in the 3 Task 3 files (IWireProtocol.cs declares the non-generic and the generic interface,
        // IChannel.cs also declares IChannelHandle)
        private static Type[] Task3Types() => new[]
        {
            typeof(IWireProtocol), typeof(IWireProtocol<>), typeof(CommandWireProtocol<>), typeof(IChannel), typeof(IChannelHandle)
        };

        // the nullable reference positions: D1, the IChannel.Command inputs that product callers pass as null (the read
        // preference of killCursors, the command payloads and post-write action of every non-batched command, the encoder
        // settings of endSessions); D4, the protocol's optional collaborators (no encoder settings and no Stable API on the
        // handshake, heartbeat, getLastError and authentication protocols; no cluster clock, read preference, payloads or
        // post-write action from the short constructors) and the streamable state's connection id (null before the first
        // execution); D2, the connection description (null during the handshake inside Open) carried by the private helpers;
        // the request message of the send helpers (null on the moreToCome path)
        private static readonly string[] s_task3Nullable =
        {
            "IChannel.Command(readPreference)", "IChannel.Command(commandPayloads)", "IChannel.Command(postWriteAction)",
            "IChannel.Command(messageEncoderSettings)",
            "IChannel.CommandAsync(readPreference)", "IChannel.CommandAsync(commandPayloads)", "IChannel.CommandAsync(postWriteAction)",
            "IChannel.CommandAsync(messageEncoderSettings)",
            "CommandWireProtocol`1._commandPayloads", "CommandWireProtocol`1._documentFieldDecryptor", "CommandWireProtocol`1._documentFieldEncryptor",
            "CommandWireProtocol`1._messageEncoderSettings", "CommandWireProtocol`1._postWriteAction", "CommandWireProtocol`1._readPreference",
            "CommandWireProtocol`1._serverApi", "CommandWireProtocol`1._clusterClock", "CommandWireProtocol`1._lastConnectionId",
            "CommandWireProtocol`1..ctor/6(messageEncoderSettings)", "CommandWireProtocol`1..ctor/6(serverApi)",
            "CommandWireProtocol`1..ctor/7(messageEncoderSettings)", "CommandWireProtocol`1..ctor/7(serverApi)",
            "CommandWireProtocol`1..ctor/12(clusterClock)", "CommandWireProtocol`1..ctor/12(readPreference)",
            "CommandWireProtocol`1..ctor/12(commandPayloads)", "CommandWireProtocol`1..ctor/12(postWriteAction)",
            "CommandWireProtocol`1..ctor/12(messageEncoderSettings)", "CommandWireProtocol`1..ctor/12(serverApi)",
            "CommandWireProtocol`1.AddErrorLabelIfRequired(connectionDescription)", "CommandWireProtocol`1.CreateCommandMessage(connectionDescription)",
            "CommandWireProtocol`1.CreateSections(connectionDescription)", "CommandWireProtocol`1.CreateType0Section(connectionDescription)",
            "CommandWireProtocol`1.SendMessageAndProcessResponse(message)", "CommandWireProtocol`1.SendMessageAndProcessResponseAsync(message)"
        };

        [Fact]
        public void Task3_reflection_sweep()
        {
            var failures = new List<string>();
            var visited = SweepAll(Task3Types(), s_task3Nullable, failures, arityKeyed: new[] { "CommandWireProtocol`1..ctor" });

            failures.Should().BeEmpty();
            s_task3Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => s_task3Nullable.Contains(key)).Should().HaveCount(s_task3Nullable.Length);
            visited.Should().HaveCount(106); // every reference position of the 5 types (independent of the annotations), counted by hand:
            // IWireProtocol 5, IWireProtocol`1 5 (the bare TResult result is skipped), IChannel 19 (2 properties, 8 + 9 method
            // positions), IChannelHandle 1, CommandWireProtocol`1 76 (13 fields, 20 constructor positions, 43 method positions;
            // the bare TCommandResult results are skipped and the two local functions are compiler-generated)
        }

        [Fact]
        public void Task3_pins()
        {
            // D3: the command result is nullable, because CommandResponseHandling.NoResponseExpected (unacknowledged writes)
            // returns default; bare type parameters, so the raw flag (2: annotated with '?'), position 1 for Task<T?>
            foreach (var type in new[] { typeof(IWireProtocol<>), typeof(CommandWireProtocol<>) })
            {
                NullableFlag(Methods(type, "Execute").Single().ReturnParameter, 0).Should().Be(2, $"{type.Name}.Execute");
                NullableFlag(Methods(type, "ExecuteAsync").Single().ReturnParameter, 1).Should().Be(2, $"{type.Name}.ExecuteAsync");
            }

            NullableFlag(Methods(typeof(CommandWireProtocol<>), "SendMessageAndProcessResponse").Single().ReturnParameter, 0).Should().Be(2);
            NullableFlag(Methods(typeof(CommandWireProtocol<>), "SendMessageAndProcessResponseAsync").Single().ReturnParameter, 1).Should().Be(2);
            NullableFlag(Methods(typeof(CommandWireProtocol<>), "ProcessResponse").Single().ReturnParameter, 0).Should().Be(1); // a reply always deserializes
            foreach (var type in new[] { typeof(IChannel), typeof(ServerChannel) })
            {
                NullableFlag(Methods(type, "Command").Single().ReturnParameter, 0).Should().Be(2, $"{type.Name}.Command");
                NullableFlag(Methods(type, "CommandAsync").Single().ReturnParameter, 1).Should().Be(2, $"{type.Name}.CommandAsync");
            }

            NullableFlag(Methods(typeof(ServerChannel), "ExecuteProtocol").Single().ReturnParameter, 0).Should().Be(2);
            NullableFlag(Methods(typeof(ServerChannel), "ExecuteProtocolAsync").Single().ReturnParameter, 1).Should().Be(2);

            // D1: IChannel.Command(Async) take the same four optional inputs as ServerChannel; C6 keeps the connection
            // description non-null (channels wrap opened connections)
            foreach (var name in new[] { "Command", "CommandAsync" })
            {
                AssertParameters(Methods(typeof(IChannel), name).Single(), "readPreference", "commandPayloads", "postWriteAction", "messageEncoderSettings");
            }

            Property(typeof(IChannel), "ConnectionDescription").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IChannel), "Connection").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IChannelHandle), "Fork").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            // D4: the optional collaborators on the three constructors; session, namespace, command and serializer are guarded
            var constructors = typeof(CommandWireProtocol<>).GetConstructors();
            AssertParameters(constructors.Single(c => c.GetParameters().Length == 6), "messageEncoderSettings", "serverApi");
            AssertParameters(constructors.Single(c => c.GetParameters().Length == 7), "messageEncoderSettings", "serverApi");
            AssertParameters(constructors.Single(c => c.GetParameters().Length == 12), "clusterClock", "readPreference", "commandPayloads", "postWriteAction", "messageEncoderSettings", "serverApi");
            foreach (var name in new[] { "_commandPayloads", "_documentFieldDecryptor", "_documentFieldEncryptor", "_messageEncoderSettings", "_postWriteAction", "_readPreference", "_serverApi", "_clusterClock", "_lastConnectionId" })
            {
                Field(typeof(CommandWireProtocol<>), name).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            foreach (var name in new[] { "_command", "_databaseNamespace", "_resultSerializer", "_session" })
            {
                Field(typeof(CommandWireProtocol<>), name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }

            // D2: the private helpers carry the (possibly null) connection description; the send helpers take the (possibly
            // null) request message; Execute(Async) take non-null inputs
            foreach (var name in new[] { "AddErrorLabelIfRequired", "CreateCommandMessage", "CreateSections", "CreateType0Section" })
            {
                AssertParameters(Methods(typeof(CommandWireProtocol<>), name).Single(), "connectionDescription");
            }

            foreach (var name in new[] { "SendMessageAndProcessResponse", "SendMessageAndProcessResponseAsync" })
            {
                AssertParameters(Methods(typeof(CommandWireProtocol<>), name).Single(), "message");
            }

            foreach (var name in new[] { "Execute", "ExecuteAsync", "MessageWasProbablySent", "ProcessResponse", "AutoEncryptFieldsIfNecessary", "AutoEncryptFieldsIfNecessaryAsync" })
            {
                AssertParameters(Methods(typeof(CommandWireProtocol<>), name).Single());
            }
        }

        [Fact]
        public void Task3_interface_parity()
        {
            AssertInterfaceParity(typeof(CommandWireProtocol<BsonDocument>), typeof(IWireProtocol<BsonDocument>));
            AssertInterfaceParity(typeof(ServerChannel), typeof(IChannelHandle));
            AssertInterfaceParity(typeof(ServerChannel), typeof(IChannel));
            AssertInterfaceParity(typeof(ServerChannel), typeof(IDisposable));
        }

        [Fact]
        public async Task CommandWireProtocol_without_settings_or_server_api_runs_on_a_connection_without_a_description()
        {
            // D2/D4: the handshake shape (HelloHelper.CreateProtocol, getLastError, authentication): no encoder settings, no
            // Stable API, NoCoreSession, and a connection whose description is still null (Open has not assigned it)
            var sent = new List<RequestCommandMessage>();
            var connection = CreateConnectionWithoutDescription(sent);
            using var operationContext = new OperationContext(NoCoreSession.NewHandle());

            var results = new[]
            {
                new CommandWireProtocol<BsonDocument>(DatabaseNamespace.Admin, new BsonDocument("ping", 1), false, BsonDocumentSerializer.Instance, null, null)
                    .Execute(operationContext, connection.Object),
                await new CommandWireProtocol<BsonDocument>(DatabaseNamespace.Admin, new BsonDocument("ping", 1), false, BsonDocumentSerializer.Instance, null, null)
                    .ExecuteAsync(operationContext, connection.Object)
            };

            results.Should().Equal(new BsonDocument("ok", 1), new BsonDocument("ok", 1));
            sent.Should().HaveCount(2);
            foreach (var message in sent)
            {
                message.MoreToCome.Should().BeFalse();
                message.PostWriteAction.Should().BeNull();
                var section = message.Sections.Should().ContainSingle().Which.Should().BeOfType<Type0CommandMessageSection<BsonDocument>>().Subject;
                section.DatabaseNamespace.Should().Be(DatabaseNamespace.Admin);
                section.SessionId.Should().BeNull();
                section.TransactionNumber.Should().NotHaveValue();
                section.Document.Should().Be(new BsonDocument("ping", 1));
            }
        }

        [Fact]
        public async Task CommandWireProtocol_returns_null_without_receiving_when_no_response_is_expected()
        {
            // D3: CommandResponseHandling.NoResponseExpected (unacknowledged writes) sends with moreToCome and returns default
            var sent = new List<RequestCommandMessage>();
            var connection = CreateConnectionWithoutDescription(sent);
            using var operationContext = new OperationContext(NoCoreSession.NewHandle());

            var protocol = new CommandWireProtocol<BsonDocument>(DatabaseNamespace.Admin, new BsonDocument("ping", 1), false, CommandResponseHandling.NoResponseExpected, BsonDocumentSerializer.Instance, null, null);
            protocol.Execute(operationContext, connection.Object).Should().BeNull();
            (await protocol.ExecuteAsync(operationContext, connection.Object)).Should().BeNull();

            sent.Should().HaveCount(2).And.OnlyContain(m => m.MoreToCome);
            connection.Verify(c => c.ReceiveMessage(It.IsAny<OperationContext>(), It.IsAny<int>(), It.IsAny<MessageEncoderSettings>()), Times.Never);
            connection.Verify(c => c.ReceiveMessageAsync(It.IsAny<OperationContext>(), It.IsAny<int>(), It.IsAny<MessageEncoderSettings>()), Times.Never);
            protocol.MoreToCome.Should().BeFalse();
        }

        // a Moq connection with a null Description that captures the sent messages and replies { ok : 1 } (a fresh reply per
        // receive, because the protocol disposes it); nothing is opened
        private static Mock<IConnection> CreateConnectionWithoutDescription(List<RequestCommandMessage> sent)
        {
            var connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
            var connection = new Mock<IConnection>();
            connection.SetupGet(c => c.ConnectionId).Returns(connectionId);
            connection.SetupGet(c => c.Description).Returns((ConnectionDescription)null);
            connection
                .Setup(c => c.SendMessage(It.IsAny<OperationContext>(), It.IsAny<RequestCommandMessage>(), It.IsAny<MessageEncoderSettings>()))
                .Callback((OperationContext _, RequestCommandMessage message, MessageEncoderSettings _) => sent.Add(message));
            connection
                .Setup(c => c.SendMessageAsync(It.IsAny<OperationContext>(), It.IsAny<RequestCommandMessage>(), It.IsAny<MessageEncoderSettings>()))
                .Callback((OperationContext _, RequestCommandMessage message, MessageEncoderSettings _) => sent.Add(message))
                .Returns(Task.CompletedTask);
            connection
                .Setup(c => c.ReceiveMessage(It.IsAny<OperationContext>(), It.IsAny<int>(), It.IsAny<MessageEncoderSettings>()))
                .Returns((OperationContext _, int responseTo, MessageEncoderSettings _) => CreateOkReply(responseTo));
            connection
                .Setup(c => c.ReceiveMessageAsync(It.IsAny<OperationContext>(), It.IsAny<int>(), It.IsAny<MessageEncoderSettings>()))
                .Returns((OperationContext _, int responseTo, MessageEncoderSettings _) => Task.FromResult(CreateOkReply(responseTo)));
            return connection;
        }

        private static ResponseCommandMessage CreateOkReply(int responseTo)
        {
            var document = new RawBsonDocument(new BsonDocument("ok", 1).ToBson());
            return new ResponseCommandMessage(responseTo + 1, responseTo, new[] { new Type0CommandMessageSection<RawBsonDocument>(document, RawBsonDocumentSerializer.Instance) }, moreToCome: false);
        }

        // ---- Task 4: channel sources, bindings and binding handles ----

        // every type declared in the 14 Task 4 files (IBinding.cs declares the eight binding interfaces and
        // IMayUseSecondaryCriteria, IChannelSource.cs also declares IChannelSourceHandle)
        private static Type[] Task4Types() => new[]
        {
            typeof(IBinding), typeof(IReadBinding), typeof(IWriteBinding), typeof(IReadWriteBinding), typeof(IReadBindingHandle),
            typeof(IWriteBindingHandle), typeof(IReadWriteBindingHandle), typeof(IMayUseSecondaryCriteria), typeof(IChannelSource),
            typeof(IChannelSourceHandle), typeof(ServerChannelSource), typeof(ChannelChannelSource), typeof(ChannelSourceHandle),
            typeof(ChannelReadBinding), typeof(ChannelReadWriteBinding), typeof(SingleServerReadBinding),
            typeof(SingleServerReadWriteBinding), typeof(ReadPreferenceBinding), typeof(WritableServerBinding),
            typeof(EndTransactionReadWriteBinding), typeof(ReadBindingHandle), typeof(ReadWriteBindingHandle)
        };

        // the binding types that declare the IReadBinding and the IWriteBinding overloads
        private static Type[] Task4ReadBindingTypes() => new[]
        {
            typeof(IReadBinding), typeof(ChannelReadBinding), typeof(ChannelReadWriteBinding), typeof(SingleServerReadBinding),
            typeof(SingleServerReadWriteBinding), typeof(ReadPreferenceBinding), typeof(WritableServerBinding),
            typeof(EndTransactionReadWriteBinding), typeof(ReadBindingHandle), typeof(ReadWriteBindingHandle)
        };

        private static Type[] Task4WriteBindingTypes() => new[]
        {
            typeof(IWriteBinding), typeof(ChannelReadWriteBinding), typeof(SingleServerReadWriteBinding), typeof(WritableServerBinding),
            typeof(EndTransactionReadWriteBinding), typeof(ReadWriteBindingHandle)
        };

        // the GetWriteChannelSource(Async) overloads are keyed by arity: two of them take two parameters (deprioritizedServers
        // or mayUseSecondary) and two take deprioritizedServers
        private static string[] Task4ArityKeyed() =>
            Task4WriteBindingTypes().SelectMany(t => new[] { $"{t.Name}.GetWriteChannelSource", $"{t.Name}.GetWriteChannelSourceAsync" }).ToArray();

        // the nullable reference positions: D11, the deprioritized servers of the two IReadBinding and four IWriteBinding
        // overloads and of every implementer (ReadPreferenceBinding and WritableServerBinding pass null from their short
        // overloads, IClusterExtensions and the selector wrapping test it, the channel and single-server bindings ignore it);
        // D13, EndTransactionReadWriteBinding's inner binding (null until first use and after RebuildInnerBinding); Pass 2e E5,
        // the may-use-secondary criteria's read preferences (AggregateToCollectionOperation.MayUseSecondary carries the
        // operation's optional read preference, null when none applies)
        private static string[] Task4Nullable() =>
            Task4ReadBindingTypes().SelectMany(t => new[] { $"{t.Name}.GetReadChannelSource(deprioritizedServers)", $"{t.Name}.GetReadChannelSourceAsync(deprioritizedServers)" })
                .Concat(Task4WriteBindingTypes().SelectMany(t => new[]
                {
                    $"{t.Name}.GetWriteChannelSource/2(deprioritizedServers)", $"{t.Name}.GetWriteChannelSource/3(deprioritizedServers)",
                    $"{t.Name}.GetWriteChannelSourceAsync/2(deprioritizedServers)", $"{t.Name}.GetWriteChannelSourceAsync/3(deprioritizedServers)"
                }))
                .Append("EndTransactionReadWriteBinding._innerBinding")
                .Append("IMayUseSecondaryCriteria.ReadPreference")
                .Append("IMayUseSecondaryCriteria.EffectiveReadPreference")
                .ToArray();

        [Fact]
        public void Task4_reflection_sweep()
        {
            var nullable = Task4Nullable();
            nullable.Should().HaveCount(47).And.OnlyHaveUniqueItems(); // 6 interface positions + 38 implementer positions + _innerBinding + 2 criteria read preferences (2e E5)

            var failures = new List<string>();
            var visited = SweepAll(Task4Types(), nullable, failures, arityKeyed: Task4ArityKeyed());

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => nullable.Contains(key)).Should().HaveCount(nullable.Length);
            visited.Should().HaveCount(343); // every reference position of the 22 types (independent of the annotations), counted by hand:
            // the four GetReadChannelSource(Async) overloads 10 positions per declaring type, the eight GetWriteChannelSource(Async)
            // overloads 24; IReadBinding 11, IWriteBinding 24, the three handle interfaces 1 each, IMayUseSecondaryCriteria 3,
            // IChannelSource 6, IChannelSourceHandle 1, ServerChannelSource 8, ChannelChannelSource 11, ChannelSourceHandle 10,
            // ChannelReadBinding 18, ChannelReadWriteBinding 40, SingleServerReadBinding 17, SingleServerReadWriteBinding 38,
            // ReadPreferenceBinding 18, WritableServerBinding 40, EndTransactionReadWriteBinding 39, ReadBindingHandle 15,
            // ReadWriteBindingHandle 41; IBinding and IReadWriteBinding 0
        }

        [Fact]
        public void Task4_pins()
        {
            // D11: the deprioritized servers are optional on every overload that takes them; the operation context and the
            // may-use-secondary criteria (RetryableWriteContext calls those overloads only with non-null criteria) are not
            foreach (var type in Task4ReadBindingTypes().Concat(Task4WriteBindingTypes()).Distinct())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.StartsWith("Get") && m.Name.Contains("ChannelSource")))
                {
                    var expected = method.GetParameters().Where(p => p.Name == "deprioritizedServers").Select(p => p.Name).ToArray();
                    AssertParameters(method, expected);
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"{type.Name}.{method.Name}");
                }
            }

            // Pass 2e E5: IMayUseSecondaryCriteria's read preferences are nullable (its only implementer,
            // AggregateToCollectionOperation.MayUseSecondary, carries the operation's optional read preference), so
            // WritableServerSelector reads ReadPreference with one '!' after CanUseSecondaries tested it for null
            Property(typeof(IMayUseSecondaryCriteria), "ReadPreference").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IMayUseSecondaryCriteria), "EffectiveReadPreference").ReadState.Should().Be(NullabilityState.Nullable);
            Property(typeof(IMayUseSecondaryCriteria), "EffectiveReadPreference").WriteState.Should().Be(NullabilityState.Nullable);

            // the channel sources and every Fork() are non-null; D12: ChannelReadWriteBinding guards its server and channel
            Property(typeof(IChannelSource), "Server").ReadState.Should().Be(NullabilityState.NotNull);
            Property(typeof(IChannelSource), "ServerDescription").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IChannelSource), "GetChannel").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IChannelSource), "GetChannelAsync").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var type in new[] { typeof(IChannelSourceHandle), typeof(IReadBindingHandle), typeof(IWriteBindingHandle), typeof(IReadWriteBindingHandle) })
            {
                Return(Methods(type, "Fork").Single()).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            AssertParameters(typeof(ChannelReadWriteBinding).GetConstructors().Single());
            AssertParameters(typeof(ChannelReadBinding).GetConstructors().Single());
            AssertParameters(typeof(ChannelChannelSource).GetConstructors().Single());

            // D13: the inner binding is nullable, and the private EnsureInnerBinding proves it non-null for the delegating reads
            Field(typeof(EndTransactionReadWriteBinding), "_innerBinding").ReadState.Should().Be(NullabilityState.Nullable);
            Methods(typeof(EndTransactionReadWriteBinding), "EnsureInnerBinding").Single().CustomAttributes
                .Where(a => a.AttributeType.Namespace == "System.Diagnostics.CodeAnalysis")
                .Select(a => a.AttributeType.Name + "(" + string.Join(",", a.ConstructorArguments.Select(c => c.Value)) + ")")
                .Should().Equal("MemberNotNullAttribute(_innerBinding)");
        }

        [Fact]
        public void Task4_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Param(Methods(typeof(IWriteBinding), "GetWriteChannelSource").Single(m => m.GetParameters().Length == 3), "mayUseSecondary").ReadState.Should().Be(NullabilityState.NotNull);
            Return(Methods(typeof(IChannelSourceHandle), "Fork").Single()).ReadState.Should().Be(NullabilityState.NotNull);

            foreach (var type in new[] { typeof(ChannelReadBinding), typeof(SingleServerReadBinding), typeof(ReadPreferenceBinding) })
            {
                AssertInterfaceParity(type, typeof(IReadBinding));
                AssertInterfaceParity(type, typeof(IDisposable));
            }

            foreach (var type in new[] { typeof(ChannelReadWriteBinding), typeof(SingleServerReadWriteBinding), typeof(WritableServerBinding), typeof(EndTransactionReadWriteBinding) })
            {
                AssertInterfaceParity(type, typeof(IReadBinding));
                AssertInterfaceParity(type, typeof(IWriteBinding));
                AssertInterfaceParity(type, typeof(IDisposable));
            }

            foreach (var @interface in new[] { typeof(IReadBindingHandle), typeof(IReadBinding), typeof(IDisposable) })
            {
                AssertInterfaceParity(typeof(ReadBindingHandle), @interface);
            }

            foreach (var @interface in new[] { typeof(IReadWriteBindingHandle), typeof(IReadBindingHandle), typeof(IWriteBindingHandle), typeof(IReadBinding), typeof(IWriteBinding), typeof(IDisposable) })
            {
                AssertInterfaceParity(typeof(ReadWriteBindingHandle), @interface);
            }

            foreach (var type in new[] { typeof(ServerChannelSource), typeof(ChannelChannelSource), typeof(ChannelSourceHandle) })
            {
                AssertInterfaceParity(type, typeof(IChannelSource));
                AssertInterfaceParity(type, typeof(IDisposable));
            }

            AssertInterfaceParity(typeof(ChannelSourceHandle), typeof(IChannelSourceHandle));
        }

        [Fact]
        public void ChannelReadWriteBinding_guards_its_server_and_hands_out_sources_for_it_without_deprioritized_servers()
        {
            // D12: the pinned server reaches a guarded constructor
            var channel = new Mock<IChannelHandle>();
            channel.Setup(c => c.Fork()).Returns(channel.Object);
            var exception = Record.Exception(() => new ChannelReadWriteBinding(null, channel.Object));
            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("server");

            // D11: a null deprioritizedServers is ignored; no network (the channel is a Moq handle whose Fork returns itself)
            var server = new Mock<IServer>().Object;
            using var operationContext = new OperationContext(NoCoreSession.NewHandle());
            using var binding = new ChannelReadWriteBinding(server, channel.Object);
            using (var source = binding.GetReadChannelSource(operationContext, null))
            {
                source.Server.Should().BeSameAs(server);
            }

            using (var source = binding.GetWriteChannelSource(operationContext, deprioritizedServers: null))
            {
                source.Server.Should().BeSameAs(server);
            }
        }

        [Fact]
        public void ReadPreferenceBinding_and_WritableServerBinding_report_their_read_preference()
        {
            var cluster = new Mock<IClusterInternal>().Object;

            using (var binding = new ReadPreferenceBinding(cluster, ReadPreference.Secondary))
            {
                binding.ReadPreference.Should().BeSameAs(ReadPreference.Secondary);
            }

            using (var binding = new WritableServerBinding(cluster))
            {
                binding.ReadPreference.Should().BeSameAs(ReadPreference.Primary);
            }
        }

        [Fact]
        public void EndTransactionReadWriteBinding_can_be_rebuilt_before_first_use_and_disposed_twice()
        {
            // D13: RebuildInnerBinding and Dispose tolerate the null inner binding
            var binding = new EndTransactionReadWriteBinding(new Mock<IClusterInternal>().Object);
            binding.ReadPreference.Should().BeSameAs(ReadPreference.Primary);

            var exception = Record.Exception(() =>
            {
                binding.RebuildInnerBinding();
                binding.Dispose();
                binding.Dispose();
            });

            exception.Should().BeNull();
        }

        // ---- Task 5: server sessions, session pool and core-session plumbing ----

        // every type declared in the 10 Task 5 files (CoreServerSessionPool.cs also declares the nested
        // ReleaseOnDisposeCoreServerSession)
        private static Type[] Task5Types() => new[]
        {
            typeof(ICoreServerSessionPool), typeof(CoreServerSession), typeof(NoCoreServerSession), typeof(WrappingCoreServerSession),
            typeof(CoreServerSessionPool), typeof(CoreServerSessionPool.ReleaseOnDisposeCoreServerSession), typeof(ICoreSessionInternal),
            typeof(ICoreSessionExtensions), typeof(NonDisposingCoreSessionHandle), typeof(ReferenceCountedCoreSession),
            typeof(TransactionActivityScope)
        };

        // the nullable reference positions: D14, the options of ICoreSessionInternal (copying its annotated implementers)
        // and of ICoreSessionExtensions (each body tests options == null), and TransactionActivityScope (the callers pass the
        // nullable CurrentTransaction, a null or activity-less transaction gives no scope, Activity.Current may be null);
        // D15, the server session Ids (copying ICoreServerSession.Id; NoCoreServerSession returns null) and the pool's
        // logger (Cluster and LoadBalancedCluster pass a null logger when logging is not configured)
        private static string[] Task5Nullable() => new[]
        {
            "ICoreSessionInternal.AbortTransaction(options)", "ICoreSessionInternal.AbortTransactionAsync(options)",
            "ICoreSessionInternal.CommitTransaction(options)", "ICoreSessionInternal.CommitTransactionAsync(options)",
            "ICoreSessionInternal.StartTransaction(transactionOptions)",
            "ICoreSessionExtensions.AbortTransaction(options)", "ICoreSessionExtensions.AbortTransactionAsync(options)",
            "ICoreSessionExtensions.CommitTransaction(options)", "ICoreSessionExtensions.CommitTransactionAsync(options)",
            "TransactionActivityScope.CreateIfNeeded(transaction)", "TransactionActivityScope.CreateIfNeeded()",
            "TransactionActivityScope._originalActivity",
            "CoreServerSession.Id", "NoCoreServerSession.Id", "WrappingCoreServerSession.Id",
            "CoreServerSessionPool..ctor(logger)", "CoreServerSessionPool._logger"
        };

        [Fact]
        public void Task5_reflection_sweep()
        {
            var nullable = Task5Nullable();
            nullable.Should().HaveCount(17).And.OnlyHaveUniqueItems(); // D14 12 + D15 5

            var failures = new List<string>();
            var visited = SweepAll(Task5Types(), nullable, failures);

            failures.Should().BeEmpty();
            nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Should().HaveCount(52); // every reference position of the 11 types (independent of the annotations), counted by hand:
            // ICoreServerSessionPool 3, CoreServerSession 3, NoCoreServerSession 3, WrappingCoreServerSession 4,
            // CoreServerSessionPool 10, ReleaseOnDisposeCoreServerSession 3, ICoreSessionInternal 7, ICoreSessionExtensions 10,
            // NonDisposingCoreSessionHandle 3, ReferenceCountedCoreSession 2, TransactionActivityScope 4
        }

        [Fact]
        public void Task5_interface_parity()
        {
            // the interfaces are annotated (oblivious positions on both sides would compare equal)
            Return(Methods(typeof(ICoreServerSessionPool), "AcquireSession").Single()).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(ICoreServerSessionPool), "ReleaseSession").Single(), "serverSession").ReadState.Should().Be(NullabilityState.NotNull);
            Param(Methods(typeof(ICoreSessionInternal), "AbortTransaction").Single(), "options").ReadState.Should().Be(NullabilityState.Nullable);

            foreach (var type in new[] { typeof(CoreServerSession), typeof(NoCoreServerSession), typeof(WrappingCoreServerSession), typeof(CoreServerSessionPool.ReleaseOnDisposeCoreServerSession) })
            {
                AssertInterfaceParity(type, typeof(ICoreServerSession));
                AssertInterfaceParity(type, typeof(IDisposable));
            }

            AssertInterfaceParity(typeof(CoreServerSessionPool), typeof(ICoreServerSessionPool));

            // the explicit ICoreSessionInternal implementations of the 1g sessions
            foreach (var type in new[] { typeof(CoreSession), typeof(NoCoreSession), typeof(WrappingCoreSession) })
            {
                AssertInterfaceParity(type, typeof(ICoreSessionInternal));
            }

            AssertInterfaceParity(typeof(NonDisposingCoreSessionHandle), typeof(ICoreSessionHandle));
            AssertInterfaceParity(typeof(ReferenceCountedCoreSession), typeof(ICoreSession));
        }

        [Fact]
        public void Server_session_Ids_and_a_transaction_activity_scope_without_a_transaction()
        {
            // D15: only NoCoreServerSession has no Id
            new NoCoreServerSession().Id.Should().BeNull();
            new CoreServerSession().Id.Should().NotBeNull();

            // D14: no scope without a transaction or without a transaction activity, and Activity.Current is restored
            var original = System.Diagnostics.Activity.Current;
            try
            {
                TransactionActivityScope.CreateIfNeeded(null).Should().BeNull();
                TransactionActivityScope.CreateIfNeeded(new CoreTransaction(1, new TransactionOptions())).Should().BeNull();

                using var activity = new System.Diagnostics.Activity("transaction").Start(); // Activity.Current ignores an activity that was never started
                System.Diagnostics.Activity.Current = original;
                var transaction = new CoreTransaction(1, new TransactionOptions()) { TransactionActivity = activity };
                using (var scope = TransactionActivityScope.CreateIfNeeded(transaction))
                {
                    scope.Should().NotBeNull();
                    System.Diagnostics.Activity.Current.Should().BeSameAs(activity);
                }

                System.Diagnostics.Activity.Current.Should().BeSameAs(original);
            }
            finally
            {
                System.Diagnostics.Activity.Current = original;
            }
        }

        [Fact]
        public void CoreServerSessionPool_without_a_logger_reuses_a_released_session()
        {
            // D15: a null logger (Cluster/LoadBalancedCluster without logging); a load-balanced cluster never expires sessions,
            // so the released session is pooled and handed out again; no server is involved (CloseAndDispose is never called)
            var cluster = new Mock<ICluster>();
            cluster.SetupGet(c => c.Description).Returns(new ClusterDescription(new ClusterId(), false, null, ClusterType.LoadBalanced, null));
            var pool = new CoreServerSessionPool(cluster.Object, null);

            BsonDocument firstId;
            using (var first = pool.AcquireSession())
            {
                firstId = first.Id;
                firstId.Should().NotBeNull();
            }

            using var second = pool.AcquireSession();
            second.Id.Should().BeSameAs(firstId);
        }

        [Fact]
        public void ICoreSessionExtensions_without_options_forward_and_with_options_on_NoCoreSession_throw_as_before()
        {
            // D14: null options take the plain overload (the session's Options is not read)
            using var cancellationTokenSource = new CancellationTokenSource();
            var token = cancellationTokenSource.Token;
            var session = new Mock<ICoreSession>();
            ICoreSessionExtensions.AbortTransaction(session.Object, null, token);
            session.Verify(s => s.AbortTransaction(token), Times.Once);
            session.VerifyGet(s => s.Options, Times.Never);

            // the hybrid '!': NoCoreSession (Options null) with non-null options throws NullReferenceException before its
            // NotSupportedException, as before (the pre-existing 1g issue)
            var options = new AbortTransactionOptions(TimeSpan.FromSeconds(1));
            Record.Exception(() => ICoreSessionExtensions.AbortTransaction(NoCoreSession.Instance, options)).Should().BeOfType<NullReferenceException>();
            Record.Exception(() => { _ = ICoreSessionExtensions.CommitTransactionAsync(NoCoreSession.Instance, new CommitTransactionOptions(TimeSpan.FromSeconds(1))); }).Should().BeOfType<NullReferenceException>();
        }
    }
}
#endif
