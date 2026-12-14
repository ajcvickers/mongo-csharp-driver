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
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using FluentAssertions;
using MongoDB.Bson.IO;
using Xunit;

namespace MongoDB.Bson.Tests.IO
{
    // Contract tests for the nullable rollout of IO/: annotations that encode a deliberate decision must be visible to consumers through reflection.
    public class NullableIOContractTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);

        private static MethodInfo Method(Type type, string name, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, parameterTypes);
            method.Should().NotBeNull($"{type.Name}.{name} should exist");
            return method;
        }

        // ---- IBsonReader ----

        [Theory]
        [InlineData("ReadString")]
        [InlineData("ReadSymbol")]
        [InlineData("ReadJavaScript")]
        [InlineData("ReadJavaScriptWithScope")]
        [InlineData("ReadBytes")]
        [InlineData("ReadBinaryData")]
        [InlineData("ReadRegularExpression")]
        [InlineData("ReadRawBsonDocument")]
        [InlineData("ReadRawBsonArray")]
        public void IBsonReader_reference_returns_should_be_non_null(string methodName)
        {
            var method = Method(typeof(IBsonReader), methodName, Type.EmptyTypes);

            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void IBsonReader_ReadName_with_decoder_should_return_non_null_and_reject_null_decoder()
        {
            var method = Method(typeof(IBsonReader), "ReadName", typeof(INameDecoder));
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);

            using var reader = new BsonDocumentReader(new BsonDocument("x", 1));
            reader.ReadStartDocument();
            reader.ReadBsonType();
            Assert.Throws<ArgumentNullException>(() => reader.ReadName((INameDecoder)null));
            reader.ReadName(Utf8NameDecoder.Instance).Should().Be("x");
        }

        [Fact]
        public void IBsonReader_values_should_actually_be_non_null()
        {
            var document = new BsonDocument
            {
                { "s", "text" },
                { "sym", BsonSymbol.Create("sym") },
                { "js", new BsonJavaScript("code") },
                { "bin", new BsonBinaryData(new byte[] { 1, 2 }) },
                { "re", new BsonRegularExpression("p", "i") }
            };
            using var reader = new BsonDocumentReader(document);
            reader.ReadStartDocument();

            reader.ReadBsonType(); reader.ReadName(); reader.ReadString().Should().NotBeNull();
            reader.ReadBsonType(); reader.ReadName(); reader.ReadSymbol().Should().NotBeNull();
            reader.ReadBsonType(); reader.ReadName(); reader.ReadJavaScript().Should().NotBeNull();
            reader.ReadBsonType(); reader.ReadName(); reader.ReadBinaryData().Should().NotBeNull();
            reader.ReadBsonType(); reader.ReadName(); reader.ReadRegularExpression().Should().NotBeNull();
        }

        [Fact]
        public void IBsonReader_PushSettings_configurator_should_be_non_null_and_applied()
        {
            var method = Method(typeof(IBsonReader), "PushSettings", typeof(Action<BsonReaderSettings>));
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);

            using var reader = new BsonDocumentReader(new BsonDocument());
            var original = ((BsonReader)reader).Settings;
            var configuratorCalls = 0;
            reader.PushSettings(s => { configuratorCalls++; s.IsFrozen.Should().BeFalse(); });
            configuratorCalls.Should().Be(1);
            ((BsonReader)reader).Settings.Should().NotBeSameAs(original);
            ((BsonReader)reader).Settings.IsFrozen.Should().BeTrue();
            reader.PopSettings();
            ((BsonReader)reader).Settings.Should().BeSameAs(original);
        }

        // ---- IBsonWriter ----

        [Theory]
        [InlineData("WriteString", typeof(string))]
        [InlineData("WriteSymbol", typeof(string))]
        [InlineData("WriteJavaScript", typeof(string))]
        [InlineData("WriteName", typeof(string))]
        [InlineData("WriteBytes", typeof(byte[]))]
        [InlineData("WriteBinaryData", typeof(BsonBinaryData))]
        [InlineData("WriteRegularExpression", typeof(BsonRegularExpression))]
        [InlineData("WriteRawBsonDocument", typeof(IByteBuffer))]
        [InlineData("WriteRawBsonArray", typeof(IByteBuffer))]
        [InlineData("PushElementNameValidator", typeof(IElementNameValidator))]
        [InlineData("PushSettings", typeof(Action<BsonWriterSettings>))]
        public void IBsonWriter_reference_parameters_should_be_non_null(string methodName, Type parameterType)
        {
            var method = Method(typeof(IBsonWriter), methodName, parameterType);

            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void IBsonWriter_WriteJavaScriptWithScope_code_should_be_non_null()
        {
            var method = Method(typeof(IBsonWriter), "WriteJavaScriptWithScope", typeof(string));

            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void IBsonWriter_Settings_should_be_non_null()
        {
            var property = typeof(IBsonWriter).GetProperty("Settings");

            __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull);
            using var writer = new BsonDocumentWriter(new BsonDocument());
            ((IBsonWriter)writer).Settings.Should().NotBeNull();
        }

        [Fact]
        public void IBsonWriter_implementations_should_reject_null_string_name_and_validator()
        {
            using var binaryWriter = new BsonBinaryWriter(new MemoryStream());
            binaryWriter.WriteStartDocument();
            Assert.Throws<ArgumentNullException>(() => binaryWriter.WriteName(null));
            binaryWriter.WriteName("x");
            Assert.Throws<ArgumentNullException>(() => binaryWriter.WriteString(null));
            Assert.Throws<ArgumentNullException>(() => binaryWriter.PushElementNameValidator(null));

            using var documentWriter = new BsonDocumentWriter(new BsonDocument());
            documentWriter.WriteStartDocument();
            documentWriter.WriteName("x");
            Assert.Throws<ArgumentNullException>(() => documentWriter.WriteString(null));
        }

        [Fact]
        public void IBsonWriter_raw_slice_parameters_should_reject_null()
        {
            using var writer = new BsonBinaryWriter(new MemoryStream());
            writer.WriteStartDocument();
            writer.WriteName("x");

            Assert.Throws<ArgumentNullException>(() => writer.WriteRawBsonDocument(null));
            Assert.Throws<ArgumentNullException>(() => writer.WriteRawBsonArray(null));
        }

        // ---- IByteBuffer, IBsonChunk, IBsonChunkSource ----

        [Fact]
        public void IByteBuffer_GetSlice_should_return_non_null()
        {
            Return(Method(typeof(IByteBuffer), "GetSlice", typeof(int), typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);

            using IByteBuffer buffer = new ByteArrayBuffer(new byte[] { 1, 2, 3, 4 }, isReadOnly: true);
            using var slice = buffer.GetSlice(1, 2);
            slice.Should().NotBeNull();
            slice.Length.Should().Be(2);
        }

        [Fact]
        public void IByteBuffer_GetBytes_destination_and_SetBytes_source_should_be_non_null()
        {
            Param(Method(typeof(IByteBuffer), "GetBytes", typeof(int), typeof(byte[]), typeof(int), typeof(int)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IByteBuffer), "SetBytes", typeof(int), typeof(byte[]), typeof(int), typeof(int)), 1).WriteState.Should().Be(NullabilityState.NotNull);

            using IByteBuffer buffer = new ByteArrayBuffer(new byte[4]);
            Assert.Throws<ArgumentNullException>(() => buffer.GetBytes(0, null, 0, 1));
            Assert.Throws<ArgumentNullException>(() => buffer.SetBytes(0, null, 0, 1));
        }

        [Fact]
        public void IBsonChunk_Fork_should_return_non_null()
        {
            Return(Method(typeof(IBsonChunk), "Fork", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);

            using IBsonChunk chunk = new ByteArrayChunk(8);
            using var fork = chunk.Fork();
            fork.Should().NotBeNull();
        }

        [Fact]
        public void IBsonChunkSource_GetChunk_should_return_non_null()
        {
            Return(Method(typeof(IBsonChunkSource), "GetChunk", typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);

            using IBsonChunkSource source = new BsonChunkPool(1, 16);
            using var chunk = source.GetChunk(8);
            chunk.Should().NotBeNull();
        }

        // ---- IElementNameValidator, INameDecoder, IStreamEfficientCopyTo ----

        [Fact]
        public void IElementNameValidator_members_should_use_non_null_names_and_return_non_null()
        {
            var child = Method(typeof(IElementNameValidator), "GetValidatorForChildContent", typeof(string));
            Param(child, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(child).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(IElementNameValidator), "IsValidElementName", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            IElementNameValidator validator = NoOpElementNameValidator.Instance;
            validator.GetValidatorForChildContent("x").Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => validator.IsValidElementName(null));
        }

        [Fact]
        public void INameDecoder_members_should_be_non_null()
        {
            var decode = Method(typeof(INameDecoder), "Decode", typeof(BsonStream), typeof(UTF8Encoding));
            Return(decode).ReadState.Should().Be(NullabilityState.NotNull);
            Param(decode, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(decode, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(INameDecoder), "Inform", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            using var stream = new MemoryStream(new byte[] { (byte)'a', (byte)'b', 0 });
            using var bsonStream = new BsonStreamAdapter(stream);
            INameDecoder decoder = Utf8NameDecoder.Instance;
            decoder.Decode(bsonStream, Utf8Encodings.Strict).Should().Be("ab");
        }

        [Fact]
        public void IStreamEfficientCopyTo_destination_should_be_non_null()
        {
            Param(Method(typeof(IStreamEfficientCopyTo), "EfficientCopyTo", typeof(Stream)), 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        // ---- extension classes ----

        [Fact]
        public void IBsonReaderExtensions_FindStringElement_should_return_nullable_and_null_when_not_found()
        {
            var method = Method(typeof(IBsonReaderExtensions), "FindStringElement", typeof(IBsonReader), typeof(string));
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);

            using (var reader = CreateReaderAtFirstValueAfterStart(new BsonDocument("a", "b")))
            {
                reader.FindStringElement("missing").Should().BeNull();
            }
            using (var reader = CreateReaderAtFirstValueAfterStart(new BsonDocument("a", "b")))
            {
                reader.FindStringElement("a").Should().Be("b");
            }
        }

        private static BsonDocumentReader CreateReaderAtFirstValueAfterStart(BsonDocument document)
        {
            var reader = new BsonDocumentReader(document);
            reader.ReadStartDocument();
            return reader;
        }

        [Fact]
        public void IBsonReaderExtensions_named_reads_should_return_non_null_references_and_take_non_null_names()
        {
            foreach (var method in typeof(IBsonReaderExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                var parameters = method.GetParameters();
                parameters[0].Name.Should().Be("reader");
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name} reader");
                if (parameters.Length == 2)
                {
                    Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name} name");
                }
                if (method.Name != "FindStringElement" && !method.ReturnType.IsValueType && method.ReturnType != typeof(void))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"{method.Name} return");
                }
            }
        }

        [Fact]
        public void IBsonReaderExtensions_named_reads_should_work_and_verify_names()
        {
            using var reader = CreateReaderAtFirstValueAfterStart(new BsonDocument { { "a", "b" }, { "c", 1 } });
            reader.ReadBsonType();
            reader.ReadString("a").Should().Be("b");
            reader.ReadBsonType();
            Assert.Throws<FormatException>(() => reader.ReadInt32("wrong"));
        }

        [Fact]
        public void IBsonWriterExtensions_parameters_should_be_non_null_and_reject_null_names()
        {
            foreach (var method in typeof(IBsonWriterExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                foreach (var parameter in method.GetParameters().Where(p => !p.ParameterType.IsValueType))
                {
                    __context.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name} {parameter.Name}");
                }
            }

            using var writer = new BsonDocumentWriter(new BsonDocument());
            writer.WriteStartDocument();
            Assert.Throws<ArgumentNullException>(() => writer.WriteString(null, "x"));
            writer.WriteString("a", "b");
            writer.WriteEndDocument();
            writer.Document.Should().Be(new BsonDocument("a", "b"));
        }
    }
}
#endif
