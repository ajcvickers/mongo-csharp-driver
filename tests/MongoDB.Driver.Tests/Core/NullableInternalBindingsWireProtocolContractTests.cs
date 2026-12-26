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
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Compression;
using MongoDB.Driver.Core.WireProtocol;
using MongoDB.Driver.Core.WireProtocol.Messages;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders;
using MongoDB.Driver.Core.WireProtocol.Messages.Encoders.BinaryEncoders;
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
                    CheckPosition(__context.Create(property), $"{type.Name}.{property.Name}", visited, failures, nullable, checkWriteState: property.SetMethod != null);
                }

                foreach (var field in type.GetFields(flags).Where(f => !type.IsEnum && !IsGenerated(f)))
                {
                    CheckPosition(__context.Create(field), $"{type.Name}.{field.Name}", visited, failures, nullable);
                }

                var methods = type.GetMethods(flags).Where(m => !IsGenerated(m) && !(m.IsSpecialName && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")))).Cast<MethodBase>();
                foreach (var method in methods.Concat(type.GetConstructors(flags).Where(c => !IsGenerated(c))))
                {
                    var name = arityKeyed != null && arityKeyed.Contains($"{type.Name}.{method.Name}") ? $"{method.Name}/{method.GetParameters().Length}" : method.Name;
                    if (method is MethodInfo methodInfo && methodInfo.ReturnType != typeof(void))
                    {
                        CheckPosition(__context.Create(methodInfo.ReturnParameter), $"{type.Name}.{name}()", visited, failures, nullable);
                    }

                    foreach (var parameter in method.GetParameters().Where(p => !IsValueByRef(p)))
                    {
                        CheckPosition(__context.Create(parameter), $"{type.Name}.{name}({parameter.Name})", visited, failures, nullable);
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
                        __context.Create(targetParameters[j]).ReadState.Should().Be(NullabilityState.Nullable, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} (widened)");
                        __context.Create(interfaceParameters[j]).ReadState.Should().Be(NullabilityState.NotNull, $"{@interface.Name}.{interfaceMethod.Name} parameter {interfaceParameters[j].Name} (widened)");
                        continue;
                    }

                    __context.Create(targetParameters[j]).ReadState.Should().Be(__context.Create(interfaceParameters[j]).ReadState, $"{implementer.Name}.{targetMethod.Name} parameter {targetParameters[j].Name} vs {@interface.Name}");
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
        private static readonly string[] __task1Nullable =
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
        private static readonly string[] __task1NullableNested =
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
            var visited = SweepAll(Task1Types(), __task1Nullable, failures);

            failures.Should().BeEquivalentTo(__task1NullableNested);
            __task1Nullable.Should().OnlyContain(key => visited.Contains(key));
            visited.Where(key => __task1Nullable.Contains(key)).Should().HaveCount(__task1Nullable.Length);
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
    }
}
#endif
