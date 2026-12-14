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

        // ---- Buffers and chunks ----

        [Fact]
        public void ByteArrayBuffer_constructors_should_reject_null_bytes()
        {
            foreach (var ctor in typeof(ByteArrayBuffer).GetConstructors())
            {
                Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull, ctor.ToString());
            }

            Assert.Throws<ArgumentNullException>(() => new ByteArrayBuffer(null));
            Assert.Throws<ArgumentNullException>(() => new ByteArrayBuffer(null, 0));
        }

        [Fact]
        public void ByteArrayBuffer_byte_array_parameters_should_be_non_null_and_GetSlice_should_return_non_null()
        {
            Param(Method(typeof(ByteArrayBuffer), "GetBytes", typeof(int), typeof(byte[]), typeof(int), typeof(int)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(ByteArrayBuffer), "SetBytes", typeof(int), typeof(byte[]), typeof(int), typeof(int)), 1).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(typeof(ByteArrayBuffer), "GetSlice", typeof(int), typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);

            using var buffer = new ByteArrayBuffer(new byte[4]);
            Assert.Throws<ArgumentNullException>(() => buffer.GetBytes(0, null, 0, 0));
            Assert.Throws<ArgumentNullException>(() => buffer.SetBytes(0, null, 0, 0));
        }

        [Fact]
        public void ByteArrayBuffer_should_throw_ObjectDisposedException_after_Dispose()
        {
            var buffer = new ByteArrayBuffer(new byte[4]);
            buffer.Dispose();

            Assert.Throws<ObjectDisposedException>(() => buffer.GetByte(0));
            Assert.Throws<ObjectDisposedException>(() => buffer.AccessBackingBytes(0));
        }

        [Fact]
        public void ByteArrayChunk_should_reject_null_bytes_and_throw_ObjectDisposedException_after_Dispose()
        {
            Param(typeof(ByteArrayChunk).GetConstructor(new[] { typeof(byte[]) }), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(typeof(ByteArrayChunk), "Fork", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<ArgumentNullException>(() => new ByteArrayChunk((byte[])null));

            var chunk = new ByteArrayChunk(new byte[] { 1, 2 });
            chunk.Bytes.Count.Should().Be(2);
            chunk.Fork().Dispose();
            chunk.Dispose();

            Assert.Throws<ObjectDisposedException>(() => chunk.Bytes);
            Assert.Throws<ObjectDisposedException>(() => chunk.Fork());
        }

        [Fact]
        public void ByteArrayChunk_bytes_field_should_be_nullable_because_Dispose_nulls_it()
        {
            var field = typeof(ByteArrayChunk).GetField("_bytes", BindingFlags.Instance | BindingFlags.NonPublic);
            field.Should().NotBeNull();

            __context.Create(field).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void ByteBufferFactory_Create_should_return_non_null_and_reject_null_source()
        {
            var method = Method(typeof(ByteBufferFactory), "Create", typeof(IBsonChunkSource), typeof(int));
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => ByteBufferFactory.Create(null, 1));
            using var pool = new BsonChunkPool(1, 16);
            using var buffer = ByteBufferFactory.Create(pool, 8);
            buffer.Should().NotBeNull();
            buffer.Capacity.Should().BeGreaterOrEqualTo(8);
        }

        [Fact]
        public void ByteBufferSlice_should_reject_null_buffer_and_expose_non_null_Buffer()
        {
            Param(typeof(ByteBufferSlice).GetConstructors().Single(), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var property = typeof(ByteBufferSlice).GetProperty("Buffer");
            property.Should().NotBeNull();
            __context.Create(property).ReadState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<ArgumentNullException>(() => new ByteBufferSlice(null, 0, 0));

            using var inner = new ByteArrayBuffer(new byte[] { 1, 2, 3 }, isReadOnly: true);
            var slice = new ByteBufferSlice(inner, 1, 2);
            slice.Buffer.Should().BeSameAs(inner);
            Assert.Throws<ArgumentNullException>(() => slice.GetBytes(0, null, 0, 0));
        }

        [Fact]
        public void SingleChunkBuffer_should_reject_null_chunk_and_throw_ObjectDisposedException_after_Dispose()
        {
            Param(typeof(SingleChunkBuffer).GetConstructors().Single(), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(typeof(SingleChunkBuffer), "GetSlice", typeof(int), typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<ArgumentNullException>(() => new SingleChunkBuffer(null, 0));

            var buffer = new SingleChunkBuffer(new ByteArrayChunk(8), 4);
            buffer.Dispose();
            buffer.Dispose();

            Assert.Throws<ObjectDisposedException>(() => buffer.GetByte(0));
            Assert.Throws<ObjectDisposedException>(() => buffer.AccessBackingBytes(0));
        }

        [Fact]
        public void SingleChunkBuffer_chunk_field_should_be_nullable_because_Dispose_nulls_it()
        {
            var field = typeof(SingleChunkBuffer).GetField("_chunk", BindingFlags.Instance | BindingFlags.NonPublic);
            field.Should().NotBeNull();

            __context.Create(field).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void MultiChunkBuffer_constructors_should_reject_null_arguments()
        {
            foreach (var ctor in typeof(MultiChunkBuffer).GetConstructors())
            {
                Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull, ctor.ToString());
            }

            Assert.Throws<ArgumentNullException>(() => new MultiChunkBuffer((IBsonChunkSource)null));
            Assert.Throws<ArgumentNullException>(() => new MultiChunkBuffer((IEnumerable<IBsonChunk>)null));
        }

        [Fact]
        public void MultiChunkBuffer_ChunkSource_should_be_nullable_and_null_when_created_from_chunks()
        {
            var property = typeof(MultiChunkBuffer).GetProperty("ChunkSource");
            property.Should().NotBeNull();
            __context.Create(property).ReadState.Should().Be(NullabilityState.Nullable);

            using var fromChunks = new MultiChunkBuffer(new IBsonChunk[] { new ByteArrayChunk(4) });
            fromChunks.ChunkSource.Should().BeNull();
            Assert.Throws<InvalidOperationException>(() => fromChunks.EnsureCapacity(100));

            using var source = new BsonChunkPool(1, 16);
            using var fromSource = new MultiChunkBuffer(source);
            fromSource.ChunkSource.Should().BeSameAs(source);
            fromSource.EnsureCapacity(20);
            fromSource.Capacity.Should().BeGreaterOrEqualTo(20);
        }

        [Fact]
        public void MultiChunkBuffer_chunks_positions_and_chunkSource_fields_should_be_nullable_and_use_after_Dispose_should_throw_ObjectDisposedException()
        {
            foreach (var name in new[] { "_chunks", "_positions", "_chunkSource" })
            {
                var field = typeof(MultiChunkBuffer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                field.Should().NotBeNull(name);
                __context.Create(field).ReadState.Should().Be(NullabilityState.Nullable, name);
            }

            var buffer = new MultiChunkBuffer(new IBsonChunk[] { new ByteArrayChunk(4), new ByteArrayChunk(4) });
            buffer.Dispose();
            buffer.Dispose();

            Assert.Throws<ObjectDisposedException>(() => buffer.GetByte(0));
            Assert.Throws<ObjectDisposedException>(() => buffer.SetByte(0, 1));
            Assert.Throws<ObjectDisposedException>(() => buffer.AccessBackingBytes(0));
            Assert.Throws<ObjectDisposedException>(() => buffer.GetSlice(0, 0));
            Assert.Throws<ObjectDisposedException>(() => buffer.EnsureCapacity(1));
        }

        [Fact]
        public void MultiChunkBuffer_GetSlice_should_return_non_null()
        {
            Return(Method(typeof(MultiChunkBuffer), "GetSlice", typeof(int), typeof(int))).ReadState.Should().Be(NullabilityState.NotNull);

            using var buffer = new MultiChunkBuffer(new IBsonChunk[] { new ByteArrayChunk(new byte[] { 1, 2 }), new ByteArrayChunk(new byte[] { 3, 4 }) }, isReadOnly: true);
            using var slice = buffer.GetSlice(1, 2);
            slice.GetByte(0).Should().Be(2);
        }

        [Fact]
        public void BsonChunkPool_Default_should_be_non_null_and_reject_null()
        {
            var property = typeof(BsonChunkPool).GetProperty("Default");
            property.Should().NotBeNull();
            var info = __context.Create(property);
            info.ReadState.Should().Be(NullabilityState.NotNull);
            info.WriteState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => BsonChunkPool.Default = null);
            BsonChunkPool.Default.Should().NotBeNull();
        }

        [Fact]
        public void BsonChunkPool_chunks_field_should_be_nullable_and_GetChunk_should_throw_after_Dispose()
        {
            var field = typeof(BsonChunkPool).GetField("_chunks", BindingFlags.Instance | BindingFlags.NonPublic);
            field.Should().NotBeNull();
            __context.Create(field).ReadState.Should().Be(NullabilityState.Nullable);

            var pool = new BsonChunkPool(2, 16);
            using (var chunk = pool.GetChunk(1))
            {
                chunk.Bytes.Count.Should().Be(16);
            }
            pool.ChunkCount.Should().Be(1);
            pool.Dispose();

            Assert.Throws<ObjectDisposedException>(() => pool.GetChunk(1));
        }

        [Fact]
        public void InputBufferChunkSource_and_OutputBufferChunkSource_should_reject_null_baseSource_and_expose_non_null_BaseSource()
        {
            foreach (var type in new[] { typeof(InputBufferChunkSource), typeof(OutputBufferChunkSource) })
            {
                Param(type.GetConstructors().Single(), 0).WriteState.Should().Be(NullabilityState.NotNull, type.Name);
                __context.Create(type.GetProperty("BaseSource")).ReadState.Should().Be(NullabilityState.NotNull, type.Name);
            }

            Assert.Throws<ArgumentNullException>(() => new InputBufferChunkSource(null));
            Assert.Throws<ArgumentNullException>(() => new OutputBufferChunkSource(null));

            using var pool = new BsonChunkPool(1, 16 * 1024);
            using var input = new InputBufferChunkSource(pool);
            using var output = new OutputBufferChunkSource(pool);
            input.BaseSource.Should().BeSameAs(pool);
            output.BaseSource.Should().BeSameAs(pool);
        }

        [Fact]
        public void ThreadStaticBuffer_should_return_non_null_bytes_and_have_nullable_backing_field()
        {
            var type = typeof(ByteArrayBuffer).Assembly.GetType("MongoDB.Bson.IO.ThreadStaticBuffer");
            type.Should().NotBeNull();
            var field = type.GetField("__buffer", BindingFlags.Static | BindingFlags.NonPublic);
            field.Should().NotBeNull();
            __context.Create(field).ReadState.Should().Be(NullabilityState.Nullable);

            using var rented = ThreadStaticBuffer.RentBuffer(10);
            rented.Bytes.Should().NotBeNull();
            rented.Bytes.Length.Should().BeGreaterOrEqualTo(10);
            __context.Create(typeof(ThreadStaticBuffer.RentedBuffer).GetProperty("Bytes")).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void RawBsonSliceHelper_GetValidatedLength_should_reject_null_slice()
        {
            Param(typeof(RawBsonSliceHelper).GetMethod("GetValidatedLength"), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var exception = Record.Exception(() => RawBsonSliceHelper.GetValidatedLength(null, "slice"));

            exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("slice");
            using var valid = new ByteArrayBuffer(new byte[] { 5, 0, 0, 0, 0 }, isReadOnly: true);
            RawBsonSliceHelper.GetValidatedLength(valid, "slice").Should().Be(5);
        }

        [Fact]
        public void JsonBuffer_should_reject_null_arguments_and_have_nullable_reader()
        {
            foreach (var ctor in typeof(JsonBuffer).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull, ctor.ToString());
            }
            var field = typeof(JsonBuffer).GetField("_reader", BindingFlags.Instance | BindingFlags.NonPublic);
            field.Should().NotBeNull();
            __context.Create(field).ReadState.Should().Be(NullabilityState.Nullable);

            Assert.Throws<ArgumentNullException>(() => new JsonBuffer((string)null));
            Assert.Throws<ArgumentNullException>(() => new JsonBuffer((TextReader)null));
            var fromString = new JsonBuffer("ab");
            fromString.Read().Should().Be('a');
            var fromReader = new JsonBuffer(new StringReader("ab"));
            fromReader.Read().Should().Be('a');
        }

        // ---- Streams, encodings, name decoding ----

        [Fact]
        public void BsonStreamExtensions_should_have_non_null_reference_parameters_and_reject_null_stream()
        {
            var methods = typeof(BsonStreamExtensions).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m => m.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false) && m.GetParameters().Length >= 1 && !m.IsPrivate)
                .Where(m => m.GetParameters().Length != 4 || m.GetParameters()[1].ParameterType != typeof(IByteBuffer)) // internal WriteSlice(offset, count) has no guards
                .ToList();
            methods.Count.Should().BeGreaterOrEqualTo(10);
            foreach (var method in methods)
            {
                var parameters = method.GetParameters();
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (!parameters[i].ParameterType.IsValueType)
                    {
                        Param(method, i).WriteState.Should().Be(NullabilityState.NotNull, $"{method.Name} parameter {parameters[i].Name}");
                    }
                }
                if (method.ReturnType == typeof(byte[]))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull);
                }
            }

            using var stream = new BsonStreamAdapter(new MemoryStream(new byte[] { 1, 0, 0, 0 }));
            Assert.Throws<ArgumentNullException>(() => BsonStreamExtensions.BackpatchSize(null, 0));
            Assert.Throws<ArgumentNullException>(() => BsonStreamExtensions.ReadBoolean(null));
            Assert.Throws<ArgumentNullException>(() => BsonStreamExtensions.ReadBytes(null, 1));
            Assert.Throws<ArgumentNullException>(() => BsonStreamExtensions.ReadBytes(stream, null, 0, 0));
            Assert.Throws<ArgumentNullException>(() => BsonStreamExtensions.WriteBytes(stream, null, 0, 0));
            Assert.Throws<ArgumentNullException>(() => BsonStreamExtensions.WriteSlice(stream, null));
            Assert.Throws<ArgumentNullException>(() => BsonStreamExtensions.WriteSlice(null, new ByteArrayBuffer(new byte[1])));
            stream.ReadBytes(4).Should().Equal(1, 0, 0, 0);
        }

        [Theory]
        [InlineData(typeof(BsonStream))]
        [InlineData(typeof(BsonStreamAdapter))]
        [InlineData(typeof(ByteBufferStream))]
        public void BsonStream_members_should_be_non_null(Type type)
        {
            Return(Method(type, "ReadCString", typeof(UTF8Encoding))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "ReadCString", typeof(UTF8Encoding)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "ReadString", typeof(UTF8Encoding))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "ReadString", typeof(UTF8Encoding)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(type, "ReadSlice")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "WriteCString", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(Method(type, "WriteCStringBytes", typeof(byte[])), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var writeString = Method(type, "WriteString", typeof(string), typeof(UTF8Encoding));
            Param(writeString, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(writeString, 1).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void BsonStream_overrides_of_System_IO_Stream_should_match_the_BCL_nullability()
        {
            // the BCL declares callback/state as nullable on BeginRead/BeginWrite
            foreach (var name in new[] { "BeginRead", "BeginWrite" })
            {
                var method = typeof(BsonStreamAdapter).GetMethod(name);
                method.Should().NotBeNull();
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
                Param(method, 3).WriteState.Should().Be(NullabilityState.Nullable, "AsyncCallback? callback");
                Param(method, 4).WriteState.Should().Be(NullabilityState.Nullable, "object? state");
            }

            using var adapter = new BsonStreamAdapter(new MemoryStream(new byte[] { 1, 0, 0, 0 }));
            var ar = adapter.BeginRead(new byte[4], 0, 4, null, null);
            adapter.EndRead(ar).Should().Be(4);
        }

        [Fact]
        public void BsonStreamAdapter_should_reject_null_arguments_and_throw_when_disposed()
        {
            Param(typeof(BsonStreamAdapter).GetConstructors().Single(), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(typeof(BsonStreamAdapter).GetProperty("BaseStream").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => new BsonStreamAdapter(null));
            var adapter = new BsonStreamAdapter(new MemoryStream(new byte[] { (byte)'a', 0 }));
            Assert.Throws<ArgumentNullException>(() => adapter.ReadCString(null));
            Assert.Throws<ArgumentNullException>(() => adapter.ReadString(null));
            Assert.Throws<ArgumentNullException>(() => adapter.WriteCString(null));
            Assert.Throws<ArgumentNullException>(() => adapter.WriteCStringBytes(null));
            Assert.Throws<ArgumentNullException>(() => adapter.WriteString(null, Utf8Encodings.Strict));
            Assert.Throws<ArgumentNullException>(() => adapter.WriteString("x", null));
            adapter.ReadCString(Utf8Encodings.Strict).Should().Be("a");

            adapter.Dispose();
            Assert.Throws<ObjectDisposedException>(() => adapter.BaseStream);
        }

        [Fact]
        public void ByteBufferStream_should_reject_null_arguments_and_throw_when_disposed()
        {
            var ctor = typeof(ByteBufferStream).GetConstructors().Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(typeof(ByteBufferStream).GetProperty("Buffer").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => new ByteBufferStream(null));
            var stream = new ByteBufferStream(new ByteArrayBuffer(new byte[] { (byte)'a', 0 }), ownsBuffer: true);
            Assert.Throws<ArgumentNullException>(() => stream.ReadCString(null));
            Assert.Throws<ArgumentNullException>(() => stream.ReadString(null));
            Assert.Throws<ArgumentNullException>(() => stream.WriteCString(null));
            Assert.Throws<ArgumentNullException>(() => stream.WriteCStringBytes(null));
            Assert.Throws<ArgumentNullException>(() => stream.Read(null, 0, 0));
            Assert.Throws<ArgumentNullException>(() => stream.Write(null, 0, 0));
            // WriteString has no explicit guards; a null argument surfaces as a NullReferenceException (unchanged behavior)
            Assert.Throws<NullReferenceException>(() => stream.WriteString(null, Utf8Encodings.Strict));
            Assert.Throws<NullReferenceException>(() => stream.WriteString("x", null));
            stream.ReadCString(Utf8Encodings.Strict).Should().Be("a");

            stream.Dispose();
            Assert.Throws<ObjectDisposedException>(() => stream.Buffer);
            Assert.Throws<ObjectDisposedException>(() => stream.ReadCStringBytes());
        }

        [Fact]
        public void ByteBufferStream_buffer_field_should_be_non_null_because_Dispose_never_clears_it()
        {
            var field = typeof(ByteBufferStream).GetField("_buffer", BindingFlags.Instance | BindingFlags.NonPublic);
            field.Should().NotBeNull();
            __context.Create(field).ReadState.Should().Be(NullabilityState.NotNull);
            field.IsInitOnly.Should().BeTrue();

            using var buffer = new ByteArrayBuffer(new byte[4]);
            var stream = new ByteBufferStream(buffer);
            stream.Dispose();
            field.GetValue(stream).Should().BeSameAs(buffer);
        }

        [Fact]
        public void BsonTrie_TryGetValue_should_use_MaybeNullWhen_false_and_return_default_on_miss()
        {
            var overloads = typeof(BsonTrie<string>).GetMethods().Where(m => m.Name == "TryGetValue").ToList();
            overloads.Count.Should().Be(2);
            foreach (var method in overloads)
            {
                var attribute = method.GetParameters()[1].GetCustomAttribute<MaybeNullWhenAttribute>();
                attribute.Should().NotBeNull(method.ToString());
                attribute.ReturnValue.Should().BeFalse();
                method.GetParameters()[1].GetCustomAttribute<NotNullWhenAttribute>().Should().BeNull();
            }
            Param(overloads.Single(m => m.GetParameters()[0].ParameterType == typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var trie = new BsonTrie<string>();
            trie.Add("ab", "value");
            trie.TryGetValue("ab", out var found).Should().BeTrue();
            found.Should().Be("value");
            trie.TryGetValue("zz", out var missing).Should().BeFalse();
            missing.Should().BeNull();
            trie.TryGetValue(new ArraySegment<byte>(new byte[] { (byte)'a', (byte)'b' }), out found).Should().BeTrue();
            trie.TryGetValue(new ArraySegment<byte>(new byte[] { (byte)'a' }), out missing).Should().BeFalse(); // prefix node without value
            missing.Should().BeNull();
            Assert.Throws<ArgumentNullException>(() => trie.TryGetValue((string)null, out _));
            Assert.Throws<ArgumentNullException>(() => trie.Add(null, "x"));

            var intTrie = new BsonTrie<int>();
            intTrie.TryGetValue("q", out var intMissing).Should().BeFalse();
            intMissing.Should().Be(0);
        }

        [Fact]
        public void BsonTrie_TryGetNode_should_use_NotNullWhen_true_and_nodes_should_report_truthfully()
        {
            foreach (var method in typeof(BsonTrie<int>).GetMethods().Where(m => m.Name == "TryGetNode"))
            {
                var parameter = method.GetParameters()[1];
                parameter.GetCustomAttribute<NotNullWhenAttribute>().Should().NotBeNull(method.ToString());
                parameter.GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();
                Param(method, 1).ReadState.Should().Be(NullabilityState.Nullable);
            }
            Return(typeof(BsonTrie<int>).GetProperty("Root").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);
            Return(typeof(BsonTrieNode<int>).GetMethod("GetChild")).ReadState.Should().Be(NullabilityState.Nullable);
            Return(typeof(BsonTrieNode<int>).GetProperty("ElementName").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);

            var trie = new BsonTrie<int>();
            trie.Add("a", 1);
            trie.Add("b", 2);
            trie.Add("c", 3);
            trie.TryGetNode(new ArraySegment<byte>(new byte[] { (byte)'b' }), out var node).Should().BeTrue();
            node.ElementName.Should().Be("b");
            node.Value.Should().Be(2);
            trie.TryGetNode(new ArraySegment<byte>(new byte[] { (byte)'x' }), out node).Should().BeFalse();
            node.Should().BeNull();
            trie.Root.GetChild((byte)'x').Should().BeNull();
            trie.Root.GetChild((byte)'a').Should().NotBeNull();
            trie.Root.HasValue.Should().BeFalse();
            Assert.Throws<InvalidOperationException>(() => trie.Root.ElementName);
        }

        [Fact]
        public void TrieNameDecoder_and_Utf8NameDecoder_should_match_INameDecoder_and_behave()
        {
            foreach (var type in new[] { typeof(TrieNameDecoder<int>), typeof(Utf8NameDecoder) })
            {
                var decode = Method(type, "Decode", typeof(BsonStream), typeof(UTF8Encoding));
                Return(decode).ReadState.Should().Be(NullabilityState.NotNull);
                Param(decode, 0).WriteState.Should().Be(NullabilityState.NotNull);
                Param(decode, 1).WriteState.Should().Be(NullabilityState.NotNull);
                Param(Method(type, "Inform", typeof(string)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            }
            Param(typeof(TrieNameDecoder<int>).GetConstructors().Single(), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(typeof(Utf8NameDecoder).GetProperty("Instance").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);

            var trie = new BsonTrie<int>();
            trie.Add("ab", 7);
            var decoder = new TrieNameDecoder<int>(trie);
            using (var stream = new BsonStreamAdapter(new MemoryStream(new byte[] { (byte)'a', (byte)'b', 0, (byte)'z', 0 })))
            {
                decoder.Decode(stream, Utf8Encodings.Strict).Should().Be("ab");
                decoder.Found.Should().BeTrue();
                decoder.Value.Should().Be(7);
                decoder.Decode(stream, Utf8Encodings.Strict).Should().Be("z");
                decoder.Found.Should().BeFalse();
                decoder.Value.Should().Be(0);
            }
            decoder.Inform("ab");
            decoder.Found.Should().BeTrue();
            decoder.Value.Should().Be(7);
            decoder.Inform("nope");
            decoder.Found.Should().BeFalse();
            decoder.Value.Should().Be(0);

            using var stream2 = new BsonStreamAdapter(new MemoryStream(new byte[] { (byte)'q', 0 }));
            Utf8NameDecoder.Instance.Decode(stream2, Utf8Encodings.Strict).Should().Be("q");
        }

        [Fact]
        public void TrieNameDecoder_Value_should_be_maybe_null_for_reference_TValue_when_not_found()
        {
            var decoder = new TrieNameDecoder<string>(new BsonTrie<string>());
            decoder.Inform("missing");
            decoder.Found.Should().BeFalse();
            decoder.Value.Should().BeNull();
            __context.Create(typeof(TrieNameDecoder<string>).GetProperty("Value")).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void Utf8Helper_and_Utf8Encodings_should_be_non_null()
        {
            var decode = Method(typeof(Utf8Helper), "DecodeUtf8String", typeof(byte[]), typeof(int), typeof(int), typeof(UTF8Encoding));
            Return(decode).ReadState.Should().Be(NullabilityState.NotNull);
            Param(decode, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(decode, 3).WriteState.Should().Be(NullabilityState.NotNull);
            Return(typeof(Utf8Encodings).GetProperty("Lenient").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);
            Return(typeof(Utf8Encodings).GetProperty("Strict").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);

            Utf8Helper.DecodeUtf8String(new byte[] { (byte)'h', (byte)'i' }, 0, 2, Utf8Encodings.Strict).Should().Be("hi");
            Utf8Helper.DecodeUtf8String(new byte[] { (byte)'h' }, 0, 1, Utf8Encodings.Strict).Should().Be("h");
            Utf8Helper.DecodeUtf8String(new byte[0], 0, 0, Utf8Encodings.Strict).Should().BeEmpty();
            Assert.Throws<NullReferenceException>(() => Utf8Helper.DecodeUtf8String(null, 0, 1, Utf8Encodings.Strict));
            Utf8Encodings.Lenient.Should().NotBeNull();
            Utf8Encodings.Strict.Should().NotBeSameAs(Utf8Encodings.Lenient);
        }

        [Fact]
        public void EncodingHelper_should_reject_null_arguments()
        {
            var method = typeof(Utf8Encodings).Assembly.GetType("MongoDB.Bson.IO.EncodingHelper").GetMethod("GetBytesUsingThreadStaticBuffer");
            method.Should().NotBeNull();
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => ((Encoding)null).GetBytesUsingThreadStaticBuffer("x"));
            Assert.Throws<ArgumentNullException>(() => Utf8Encodings.Strict.GetBytesUsingThreadStaticBuffer(null));
            using var segment = Utf8Encodings.Strict.GetBytesUsingThreadStaticBuffer("ab");
            segment.Segment.Count.Should().Be(2);
        }

        [Fact]
        public void NoOpElementNameValidator_should_match_IElementNameValidator()
        {
            var validate = Method(typeof(NoOpElementNameValidator), "IsValidElementName", typeof(string));
            Param(validate, 0).WriteState.Should().Be(NullabilityState.NotNull);
            var child = Method(typeof(NoOpElementNameValidator), "GetValidatorForChildContent", typeof(string));
            Param(child, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(child).ReadState.Should().Be(NullabilityState.NotNull);
            Return(typeof(NoOpElementNameValidator).GetProperty("Instance").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => NoOpElementNameValidator.Instance.IsValidElementName(null));
            NoOpElementNameValidator.Instance.IsValidElementName("$any").Should().BeTrue();
            NoOpElementNameValidator.Instance.GetValidatorForChildContent("x").Should().BeSameAs(NoOpElementNameValidator.Instance);
        }

        [Fact]
        public void ArrayElementNameAccelerator_should_return_non_null_bytes()
        {
            var type = typeof(Utf8Encodings).Assembly.GetType("MongoDB.Bson.IO.ArrayElementNameAccelerator");
            type.Should().NotBeNull();
            Return(type.GetMethod("GetElementNameBytes")).ReadState.Should().Be(NullabilityState.NotNull);
            Return(type.GetProperty("Default").GetMethod).ReadState.Should().Be(NullabilityState.NotNull);
            var accelerator = new ArrayElementNameAccelerator(10);
            accelerator.GetElementNameBytes(3).Should().Equal((byte)'3');
            accelerator.GetElementNameBytes(12345).Should().Equal(Encoding.ASCII.GetBytes("12345"));
        }

        // ---- Task 4: reader/writer bases, settings, bookmarks, contexts ----

        private static NullabilityInfo Prop(Type type, string name, BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
        {
            var property = type.GetProperty(name, flags);
            property.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(property);
        }

        private static NullabilityInfo Field(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            field.Should().NotBeNull($"{type.Name}.{name} should exist");
            return __context.Create(field);
        }

        private static Type InternalType(string name)
        {
            var type = typeof(Utf8Encodings).Assembly.GetType("MongoDB.Bson.IO." + name);
            type.Should().NotBeNull();
            return type;
        }

        private static bool HasAttribute(ICustomAttributeProvider provider, string name) =>
            provider.GetCustomAttributes(false).Any(a => a.GetType().Name == name);

        [Theory]
        [InlineData(typeof(BsonBinaryReaderSettings))]
        [InlineData(typeof(BsonBinaryWriterSettings))]
        [InlineData(typeof(BsonDocumentReaderSettings))]
        [InlineData(typeof(BsonDocumentWriterSettings))]
        [InlineData(typeof(JsonReaderSettings))]
        [InlineData(typeof(JsonWriterSettings))]
        public void Settings_Clone_and_Defaults_should_be_non_null_and_Defaults_setter_should_accept_null(Type type)
        {
            Return(type.GetMethod("Clone", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);
            var defaults = Prop(type, "Defaults");
            defaults.ReadState.Should().Be(NullabilityState.NotNull);
            defaults.WriteState.Should().Be(NullabilityState.Nullable);

            var property = type.GetProperty("Defaults");
            var original = property.GetValue(null);
            try
            {
                property.SetValue(null, null);
                property.GetValue(null).Should().NotBeNull().And.BeOfType(type);
                var instance = Activator.CreateInstance(type);
                type.GetMethod("Clone", Type.EmptyTypes).Invoke(instance, null).Should().NotBeNull().And.NotBeSameAs(instance);
            }
            finally
            {
                property.SetValue(null, original);
            }
        }

        [Fact]
        public void Base_settings_Clone_FrozenCopy_and_Freeze_should_be_non_null()
        {
            foreach (var type in new[] { typeof(BsonReaderSettings), typeof(BsonWriterSettings) })
            {
                Return(type.GetMethod("Clone")).ReadState.Should().Be(NullabilityState.NotNull);
                Return(type.GetMethod("Freeze")).ReadState.Should().Be(NullabilityState.NotNull);
                Return(type.GetMethod("FrozenCopy")).ReadState.Should().Be(NullabilityState.NotNull);
                Return(type.GetMethod("CloneImplementation", BindingFlags.NonPublic | BindingFlags.Instance)).ReadState.Should().Be(NullabilityState.NotNull);
            }
            var settings = new BsonDocumentReaderSettings();
            settings.FrozenCopy().IsFrozen.Should().BeTrue();
            settings.IsFrozen.Should().BeFalse();
            settings.Clone().Should().NotBeSameAs(settings);
        }

        [Fact]
        public void Binary_settings_Encoding_should_be_non_null_defaulted_and_reject_null()
        {
            Prop(typeof(BsonBinaryReaderSettings), "Encoding").WriteState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonBinaryReaderSettings), "Encoding").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonBinaryWriterSettings), "Encoding").WriteState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonBinaryWriterSettings), "Encoding").ReadState.Should().Be(NullabilityState.NotNull);

            var reader = new BsonBinaryReaderSettings();
            reader.Encoding.Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => reader.Encoding = null);
            var writer = new BsonBinaryWriterSettings();
            writer.Encoding.Should().NotBeNull();
            Assert.Throws<ArgumentNullException>(() => writer.Encoding = null);
            reader.Clone().Encoding.Should().BeSameAs(reader.Encoding);
            writer.Clone().Encoding.Should().BeSameAs(writer.Encoding);
            reader.Freeze();
            Assert.Throws<InvalidOperationException>(() => reader.Encoding = new UTF8Encoding());
        }

        [Fact]
        public void JsonWriterSettings_IndentChars_NewLineChars_and_ShellVersion_should_be_nullable_because_the_setters_accept_null()
        {
            Prop(typeof(JsonWriterSettings), "IndentChars").ReadState.Should().Be(NullabilityState.Nullable);
            Prop(typeof(JsonWriterSettings), "IndentChars").WriteState.Should().Be(NullabilityState.Nullable);
            Prop(typeof(JsonWriterSettings), "NewLineChars").ReadState.Should().Be(NullabilityState.Nullable);
            Prop(typeof(JsonWriterSettings), "NewLineChars").WriteState.Should().Be(NullabilityState.Nullable);
            Prop(typeof(JsonWriterSettings), "ShellVersion").ReadState.Should().Be(NullabilityState.Nullable);

            var settings = new JsonWriterSettings();
            settings.IndentChars.Should().Be("  ");
            settings.NewLineChars.Should().Be("\r\n");
            settings.ShellVersion.Should().BeNull();
            settings.IndentChars = null;
            settings.NewLineChars = null;
            settings.IndentChars.Should().BeNull();
            settings.NewLineChars.Should().BeNull();
            settings.Clone().IndentChars.Should().BeNull();
            settings.Clone().NewLineChars.Should().BeNull();
        }

        [Fact]
        public void BsonReader_and_BsonWriter_should_reject_null_settings_and_expose_non_null_Settings()
        {
            Param(typeof(BsonReader).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(typeof(BsonWriter).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonReader), "Settings").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonWriter), "Settings").ReadState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => new BsonDocumentReader(new BsonDocument(), null)).ParamName.Should().Be("settings");
            Assert.Throws<ArgumentNullException>(() => new BsonDocumentWriter(new BsonDocument(), null)).ParamName.Should().Be("settings");
            new BsonDocumentReader(new BsonDocument()).Settings.Should().NotBeNull();
            new BsonDocumentWriter(new BsonDocument()).Settings.Should().NotBeNull();
        }

        [Fact]
        public void BsonReader_CurrentName_and_BsonWriter_Name_should_be_nullable_and_null_before_a_name_is_read_or_written()
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            Prop(typeof(BsonReader), "CurrentName", flags).ReadState.Should().Be(NullabilityState.Nullable);
            Prop(typeof(BsonReader), "CurrentName", flags).WriteState.Should().Be(NullabilityState.Nullable);
            Prop(typeof(BsonWriter), "Name", flags).ReadState.Should().Be(NullabilityState.Nullable);

            var reader = new BsonDocumentReader(new BsonDocument("a", 1));
            typeof(BsonReader).GetProperty("CurrentName", flags).GetValue(reader).Should().BeNull();
            reader.ReadStartDocument();
            reader.ReadBsonType();
            typeof(BsonReader).GetProperty("CurrentName", flags).GetValue(reader).Should().Be("a");

            var writer = new BsonDocumentWriter(new BsonDocument());
            typeof(BsonWriter).GetProperty("Name", flags).GetValue(writer).Should().BeNull();
            writer.WriteStartDocument();
            writer.WriteName("a");
            typeof(BsonWriter).GetProperty("Name", flags).GetValue(writer).Should().Be("a");
        }

        [Fact]
        public void BsonWriter_should_reject_null_name_and_null_validator_and_keep_the_validator_stack_balanced()
        {
            Param(typeof(BsonWriter).GetMethod("WriteName"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(typeof(BsonWriter).GetMethod("PushElementNameValidator"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Field(typeof(BsonWriter), "_elementNameValidator").ReadState.Should().Be(NullabilityState.NotNull);
            Field(typeof(BsonWriter), "_name").ReadState.Should().Be(NullabilityState.Nullable);
            Field(typeof(BsonReader), "_currentName").ReadState.Should().Be(NullabilityState.Nullable);

            var writer = new BsonDocumentWriter(new BsonDocument());
            writer.WriteStartDocument();
            Assert.Throws<ArgumentNullException>(() => writer.WriteName(null)).ParamName.Should().Be("name");
            Assert.Throws<ArgumentNullException>(() => writer.PushElementNameValidator(null)).ParamName.Should().Be("validator");
            writer.WriteName("a");
            writer.WriteInt32(1);
            writer.WriteEndDocument();
            writer.Dispose();
            Assert.Throws<ObjectDisposedException>(() => writer.WriteName("b"));
        }

        [Fact]
        public void BsonWriter_PushSettings_and_BsonReader_PushSettings_should_have_non_null_parameter_and_restore_settings()
        {
            Param(typeof(BsonReader).GetMethod("PushSettings"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(typeof(BsonWriter).GetMethod("PushSettings"), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var writer = new BsonDocumentWriter(new BsonDocument());
            var original = writer.Settings;
            writer.PushSettings(s => s.MaxSerializationDepth = 5);
            writer.Settings.MaxSerializationDepth.Should().Be(5);
            writer.PopSettings();
            writer.Settings.Should().BeSameAs(original);
        }

        [Fact]
        public void BsonReader_and_BsonWriter_virtual_and_abstract_members_should_be_non_null()
        {
            foreach (var name in new[] { "ReadName", "ReadString", "ReadSymbol", "ReadJavaScript", "ReadJavaScriptWithScope", "ReadRawBsonArray", "ReadRawBsonDocument", "GetBookmark" })
            {
                foreach (var method in typeof(BsonReader).GetMethods().Where(m => m.Name == name))
                {
                    Return(method).ReadState.Should().Be(NullabilityState.NotNull, $"BsonReader.{name}");
                }
            }
            Param(typeof(BsonReader).GetMethod("ReadName", new[] { typeof(INameDecoder) }), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(typeof(BsonReader).GetMethod("ReturnToBookmark"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "WriteJavaScript", "WriteJavaScriptWithScope", "WriteString", "WriteSymbol", "WriteBytes", "WriteBinaryData", "WriteRegularExpression", "WriteRawBsonArray", "WriteRawBsonDocument" })
            {
                Param(typeof(BsonWriter).GetMethod(name), 0).WriteState.Should().Be(NullabilityState.NotNull, $"BsonWriter.{name}");
            }
        }

        [Fact]
        public void BsonReader_and_BsonWriter_throw_helpers_should_be_marked_DoesNotReturn_and_throw()
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (var type in new[] { typeof(BsonReader), typeof(BsonWriter) })
            {
                HasAttribute(type.GetMethod("ThrowInvalidState", flags), "DoesNotReturnAttribute").Should().BeTrue(type.Name);
                HasAttribute(type.GetMethod("ThrowInvalidContextType", flags), "DoesNotReturnAttribute").Should().BeTrue(type.Name);
            }
            HasAttribute(typeof(BsonReader).GetMethod("ThrowObjectDisposedException", flags), "DoesNotReturnAttribute").Should().BeTrue();
            HasAttribute(typeof(BsonReaderSettings).GetMethod("ThrowFrozenException", flags), "DoesNotReturnAttribute").Should().BeTrue();
            HasAttribute(typeof(BsonWriterSettings).GetMethod("ThrowFrozenException", flags), "DoesNotReturnAttribute").Should().BeTrue();

            var reader = new BsonDocumentReader(new BsonDocument());
            Assert.Throws<InvalidOperationException>(() => reader.ReadEndDocument());
            Assert.Throws<ObjectDisposedException>(() => { reader.Dispose(); reader.ReadStartDocument(); });
        }

        [Fact]
        public void Bookmarks_should_expose_nullable_CurrentName()
        {
            Prop(typeof(BsonReaderBookmark), "CurrentName").ReadState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonReaderBookmark).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(), 2).WriteState.Should().Be(NullabilityState.Nullable);

            var reader = new BsonDocumentReader(new BsonDocument("a", 1));
            reader.GetBookmark().CurrentName.Should().BeNull();
            reader.ReadStartDocument();
            reader.ReadBsonType();
            var bookmark = reader.GetBookmark();
            bookmark.CurrentName.Should().Be("a");
            reader.ReadName();
            reader.ReadInt32();
            reader.ReturnToBookmark(bookmark);
            reader.ReadName().Should().Be("a");

            using var binary = new BsonBinaryReader(new MemoryStream(new BsonDocument("a", 1).ToBson()));
            binary.GetBookmark().CurrentName.Should().BeNull();
            using var json = new JsonReader("{a:1}");
            json.GetBookmark().CurrentName.Should().BeNull();
        }

        [Fact]
        public void JsonReaderBookmark_token_and_value_members_should_be_nullable_and_null_on_a_fresh_reader()
        {
            var type = typeof(JsonReaderBookmark);
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (var name in new[] { "CurrentToken", "CurrentValue", "PushedToken" })
            {
                Prop(type, name, flags).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
            var ctor = type.GetConstructors(flags).Single();
            foreach (var index in new[] { 4, 5, 6 })
            {
                Param(ctor, index).WriteState.Should().Be(NullabilityState.Nullable, ctor.GetParameters()[index].Name);
            }

            using var reader = new JsonReader("{a:1}");
            var bookmark = reader.GetBookmark();
            type.GetProperty("CurrentToken", flags).GetValue(bookmark).Should().BeNull();
            type.GetProperty("CurrentValue", flags).GetValue(bookmark).Should().BeNull();
            type.GetProperty("PushedToken", flags).GetValue(bookmark).Should().BeNull();
            reader.ReadStartDocument();
            reader.ReturnToBookmark(bookmark);
            reader.ReadStartDocument();
            reader.ReadName().Should().Be("a");
        }

        [Fact]
        public void BsonDocumentReaderBookmark_CurrentValue_should_be_nullable_and_null_at_end_of_array()
        {
            var type = typeof(BsonDocumentReaderBookmark);
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            Prop(type, "CurrentValue", flags).ReadState.Should().Be(NullabilityState.Nullable);
            Param(type.GetConstructors(flags).Single(), 4).WriteState.Should().Be(NullabilityState.Nullable);

            var reader = new BsonDocumentReader(new BsonDocument("a", new BsonArray()));
            reader.ReadStartDocument();
            reader.ReadName();
            reader.ReadStartArray();
            reader.ReadBsonType().Should().Be(BsonType.EndOfDocument);
            reader.State.Should().Be(BsonReaderState.EndOfArray);
            var bookmark = reader.GetBookmark();
            type.GetProperty("CurrentValue", flags).GetValue(bookmark).Should().BeNull();
            reader.ReturnToBookmark(bookmark);
            reader.State.Should().Be(BsonReaderState.EndOfArray);
        }

        [Fact]
        public void BsonBinaryReaderContext_ElementName_should_be_nullable_and_null_by_default()
        {
            var type = InternalType("BsonBinaryReaderContext");
            Prop(type, "ElementName").ReadState.Should().Be(NullabilityState.Nullable);
            Prop(type, "ElementName").WriteState.Should().Be(NullabilityState.Nullable);
            var context = Activator.CreateInstance(type, ContextType.Document, 0L, 0L);
            type.GetProperty("ElementName").GetValue(context).Should().BeNull();
        }

        [Fact]
        public void BsonDocumentReaderContext_parent_document_array_and_TryGetNextValue_should_be_nullable()
        {
            var type = InternalType("BsonDocumentReaderContext");
            Return(type.GetMethod("PopContext")).ReadState.Should().Be(NullabilityState.Nullable);
            Return(type.GetMethod("Clone")).ReadState.Should().Be(NullabilityState.NotNull);
            Prop(type, "Document", BindingFlags.NonPublic | BindingFlags.Instance).ReadState.Should().Be(NullabilityState.Nullable);
            Prop(type, "Array", BindingFlags.NonPublic | BindingFlags.Instance).ReadState.Should().Be(NullabilityState.Nullable);
            foreach (var ctor in type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Where(c => c.GetParameters().Length == 3))
            {
                Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable);
            }

            var tryGetNextValue = type.GetMethod("TryGetNextValue");
            var outParameter = tryGetNextValue.GetParameters()[0];
            var attribute = outParameter.GetCustomAttribute<NotNullWhenAttribute>();
            attribute.Should().NotBeNull();
            attribute.ReturnValue.Should().BeTrue();
            __context.Create(outParameter).WriteState.Should().Be(NullabilityState.Nullable);

            var array = new BsonArray { 1 };
            var root = Activator.CreateInstance(type, BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { null, ContextType.Array, array }, null);
            type.GetMethod("PopContext").Invoke(root, null).Should().BeNull();
            var args = new object[] { null };
            ((bool)tryGetNextValue.Invoke(root, args)).Should().BeTrue();
            args[0].Should().Be((BsonInt32)1);
            ((bool)tryGetNextValue.Invoke(root, args)).Should().BeFalse();
            args[0].Should().BeNull();
        }

        [Fact]
        public void BsonDocumentWriterContext_parent_name_document_array_and_code_should_be_nullable()
        {
            var type = InternalType("BsonDocumentWriterContext");
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (var name in new[] { "ParentContext", "Name", "Document", "Array", "Code" })
            {
                Prop(type, name, flags).ReadState.Should().Be(NullabilityState.Nullable, name);
            }
            Prop(type, "Name", flags).WriteState.Should().Be(NullabilityState.Nullable);

            var root = Activator.CreateInstance(type, flags, null, new object[] { null, ContextType.JavaScriptWithScope, "code" }, null);
            type.GetProperty("ParentContext", flags).GetValue(root).Should().BeNull();
            type.GetProperty("Name", flags).GetValue(root).Should().BeNull();
            type.GetProperty("Document", flags).GetValue(root).Should().BeNull();
            type.GetProperty("Array", flags).GetValue(root).Should().BeNull();
            type.GetProperty("Code", flags).GetValue(root).Should().Be("code");
        }

        [Fact]
        public void JsonReaderContext_PopContext_should_be_nullable_at_the_root()
        {
            var type = InternalType("JsonReaderContext");
            Return(type.GetMethod("PopContext")).ReadState.Should().Be(NullabilityState.Nullable);
            Return(type.GetMethod("Clone")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single(c => c.GetParameters().Length == 2), 0).WriteState.Should().Be(NullabilityState.Nullable);

            var root = Activator.CreateInstance(type, BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { null, ContextType.TopLevel }, null);
            type.GetMethod("PopContext").Invoke(root, null).Should().BeNull();
            var child = Activator.CreateInstance(type, BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { root, ContextType.Document }, null);
            type.GetMethod("PopContext").Invoke(child, null).Should().BeSameAs(root);
            type.GetMethod("PopContext").Invoke(type.GetMethod("Clone").Invoke(child, null), null).Should().BeSameAs(root);
        }

        [Fact]
        public void JsonWriterContext_parent_and_indentation_should_be_nullable_and_follow_the_indent_chars()
        {
            var type = InternalType("JsonWriterContext");
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            Prop(type, "ParentContext", flags).ReadState.Should().Be(NullabilityState.Nullable);
            Prop(type, "Indentation", flags).ReadState.Should().Be(NullabilityState.Nullable);
            var ctor = type.GetConstructors(flags).Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(ctor, 2).WriteState.Should().Be(NullabilityState.Nullable);

            var root = ctor.Invoke(new object[] { null, ContextType.TopLevel, "  " });
            type.GetProperty("ParentContext", flags).GetValue(root).Should().BeNull();
            type.GetProperty("Indentation", flags).GetValue(root).Should().Be("  ");
            var child = ctor.Invoke(new object[] { root, ContextType.Document, "  " });
            type.GetProperty("ParentContext", flags).GetValue(child).Should().BeSameAs(root);
            type.GetProperty("Indentation", flags).GetValue(child).Should().Be("    ");
            var nullRoot = ctor.Invoke(new object[] { null, ContextType.TopLevel, null });
            type.GetProperty("Indentation", flags).GetValue(nullRoot).Should().BeNull();
        }

        // ---- BsonBinaryReader / BsonBinaryWriter ----

        private static byte[] BinaryDocument() =>
            new BsonDocument { { "b", new BsonBinaryData(new byte[] { 1, 2, 3 }) }, { "s", "text" }, { "d", new BsonDocument("x", 1) }, { "a", new BsonArray { 1 } } }.ToBson();

        [Fact]
        public void BsonBinaryReader_constructors_should_reject_null_and_expose_non_null_streams_and_settings()
        {
            var ctors = typeof(BsonBinaryReader).GetConstructors();
            foreach (var ctor in ctors)
            {
                foreach (var i in Enumerable.Range(0, ctor.GetParameters().Length))
                {
                    Param(ctor, i).WriteState.Should().Be(NullabilityState.NotNull);
                }
            }
            Prop(typeof(BsonBinaryReader), "BaseStream").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonBinaryReader), "BsonStream").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonBinaryReader), "Settings", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ReadState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => new BsonBinaryReader(null)).ParamName.Should().Be("stream");
            Assert.Throws<ArgumentNullException>(() => new BsonBinaryReader(new MemoryStream(), null)).ParamName.Should().Be("settings");
            Assert.Throws<ArgumentNullException>(() => new BsonBinaryReader(null, new BsonBinaryReaderSettings())).ParamName.Should().Be("stream");

            using var stream = new MemoryStream(BinaryDocument());
            using var reader = new BsonBinaryReader(stream);
            reader.BaseStream.Should().BeSameAs(stream);
            reader.BsonStream.Should().NotBeNull();
            reader.Settings.Should().NotBeNull();
            reader.Settings.Encoding.Should().NotBeNull();
        }

        [Fact]
        public void BsonBinaryReader_read_members_should_be_non_null_and_return_values()
        {
            foreach (var name in new[] { "ReadString", "ReadSymbol", "ReadJavaScript", "ReadJavaScriptWithScope", "ReadBytes", "ReadBinaryData", "ReadRegularExpression", "ReadRawBsonDocument", "ReadRawBsonArray", "GetBookmark" })
            {
                Return(Method(typeof(BsonBinaryReader), name, Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Param(Method(typeof(BsonBinaryReader), "ReadName", typeof(INameDecoder)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(typeof(BsonBinaryReader), "ReadName", typeof(INameDecoder))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(BsonBinaryReader), "ReturnToBookmark", typeof(BsonReaderBookmark)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            using var stream = new MemoryStream(BinaryDocument());
            using var reader = new BsonBinaryReader(stream);
            reader.ReadStartDocument();
            reader.ReadName().Should().Be("b");
            reader.ReadBinaryData().Bytes.Should().Equal(1, 2, 3);
            reader.ReadName().Should().Be("s");
            reader.ReadString().Should().Be("text");
            reader.ReadName().Should().Be("d");
            reader.ReadRawBsonDocument().Should().NotBeNull();
            reader.ReadName().Should().Be("a");
            reader.ReadRawBsonArray().Should().NotBeNull();
            reader.ReadEndDocument();

            using var stream2 = new MemoryStream(new BsonDocument("b", new BsonBinaryData(new byte[] { 4, 5 })).ToBson());
            using var reader2 = new BsonBinaryReader(stream2);
            reader2.ReadStartDocument();
            reader2.ReadName("b");
            reader2.ReadBytes().Should().Equal(4, 5);
        }

        [Fact]
        public void BsonBinaryReader_ReadName_should_reject_null_decoder_set_CurrentName_and_SkipName_should_clear_it()
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var currentName = typeof(BsonReader).GetProperty("CurrentName", flags);
            using var stream = new MemoryStream(new BsonDocument { { "a", 1 }, { "b", 2 } }.ToBson());
            using var reader = new BsonBinaryReader(stream);
            Assert.Throws<ArgumentNullException>(() => reader.ReadName(null)).ParamName.Should().Be("nameDecoder");
            reader.ReadStartDocument();
            currentName.GetValue(reader).Should().BeNull();
            reader.ReadName().Should().Be("a");
            currentName.GetValue(reader).Should().Be("a");
            reader.ReadInt32();
            reader.ReadBsonType();
            reader.SkipName();
            currentName.GetValue(reader).Should().BeNull();
        }

        [Fact]
        public void BsonBinaryReader_Dispose_should_not_clear_its_streams_and_further_reads_should_throw_ObjectDisposedException()
        {
            using var stream = new MemoryStream(BinaryDocument());
            var reader = new BsonBinaryReader(stream);
            reader.ReadStartDocument();
            reader.Dispose();
            reader.BaseStream.Should().BeSameAs(stream);
            reader.BsonStream.Should().NotBeNull();
            reader.Settings.Should().NotBeNull();
            reader.State.Should().Be(BsonReaderState.Closed);
            Assert.Throws<ObjectDisposedException>(() => reader.ReadBsonType());
            Assert.Throws<ObjectDisposedException>(() => reader.ReadString());
            Assert.Throws<ObjectDisposedException>(() => reader.ReadName(Utf8NameDecoder.Instance));
        }

        [Fact]
        public void BsonBinaryReader_ReturnToBookmark_should_restore_name_and_position()
        {
            using var stream = new MemoryStream(new BsonDocument("a", 1).ToBson());
            using var reader = new BsonBinaryReader(stream);
            reader.ReadStartDocument();
            reader.ReadBsonType();
            var bookmark = reader.GetBookmark();
            reader.ReadName().Should().Be("a");
            reader.ReturnToBookmark(bookmark);
            reader.State.Should().Be(BsonReaderState.Name);
            reader.ReadName().Should().Be("a");
            Assert.Throws<NullReferenceException>(() => reader.ReturnToBookmark(null));
        }

        [Fact]
        public void BsonBinaryWriter_constructors_should_reject_null_and_expose_non_null_streams_and_settings()
        {
            foreach (var ctor in typeof(BsonBinaryWriter).GetConstructors())
            {
                foreach (var i in Enumerable.Range(0, ctor.GetParameters().Length))
                {
                    Param(ctor, i).WriteState.Should().Be(NullabilityState.NotNull);
                }
            }
            Prop(typeof(BsonBinaryWriter), "BaseStream").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonBinaryWriter), "BsonStream").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(BsonBinaryWriter), "Settings", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ReadState.Should().Be(NullabilityState.NotNull);

            Assert.Throws<ArgumentNullException>(() => new BsonBinaryWriter(null)).ParamName.Should().Be("stream");
            Assert.Throws<ArgumentNullException>(() => new BsonBinaryWriter(new MemoryStream(), null)).ParamName.Should().Be("settings");
            Assert.Throws<ArgumentNullException>(() => new BsonBinaryWriter(null, new BsonBinaryWriterSettings())).ParamName.Should().Be("stream");

            using var stream = new MemoryStream();
            using var writer = new BsonBinaryWriter(stream);
            writer.BaseStream.Should().BeSameAs(stream);
            writer.BsonStream.Should().NotBeNull();
            writer.Settings.Should().NotBeNull();
        }

        [Fact]
        public void BsonBinaryWriter_write_parameters_should_be_non_null_because_null_throws()
        {
            foreach (var name in new[] { "WriteBinaryData", "WriteBytes", "WriteString", "WriteSymbol", "WriteJavaScript", "WriteJavaScriptWithScope", "WriteRegularExpression", "WriteRawBsonDocument", "WriteRawBsonArray" })
            {
                var method = typeof(BsonBinaryWriter).GetMethods().Single(m => m.Name == name && m.DeclaringType == typeof(BsonBinaryWriter));
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
            }

            Action<Action<BsonBinaryWriter>, Type> expect = (call, exception) =>
            {
                using var stream = new MemoryStream();
                using var writer = new BsonBinaryWriter(stream);
                writer.WriteStartDocument();
                writer.WriteName("x");
                var thrown = Record.Exception(() => call(writer));
                thrown.Should().NotBeNull();
                thrown.Should().BeOfType(exception);
            };
            expect(w => w.WriteBytes(null), typeof(NullReferenceException));
            expect(w => w.WriteBinaryData(null), typeof(NullReferenceException));
            expect(w => w.WriteRegularExpression(null), typeof(NullReferenceException));
            expect(w => w.WriteString(null), typeof(ArgumentNullException));
            expect(w => w.WriteSymbol(null), typeof(ArgumentNullException));
            expect(w => w.WriteJavaScript(null), typeof(ArgumentNullException));
            expect(w => w.WriteRawBsonDocument(null), typeof(ArgumentNullException));
            expect(w => w.WriteRawBsonArray(null), typeof(ArgumentNullException));
        }

        [Fact]
        public void BsonBinaryWriter_should_write_values_with_names_and_report_invalid_state_when_no_name_was_written()
        {
            using var stream = new MemoryStream();
            using var writer = new BsonBinaryWriter(stream);
            writer.WriteStartDocument();
            Assert.Throws<InvalidOperationException>(() => writer.WriteString("v")); // no name yet: state is Name, so the name helper (which needs Name) is unreachable
            writer.WriteName("s");
            writer.WriteString("v");
            writer.WriteName("arr");
            writer.WriteStartArray();
            writer.WriteString("e"); // array elements use generated names and never read Name
            writer.WriteEndArray();
            writer.WriteEndDocument();
            writer.Flush();
            MongoDB.Bson.Serialization.BsonSerializer.Deserialize<BsonDocument>(stream.ToArray()).Should().Be(new BsonDocument { { "s", "v" }, { "arr", new BsonArray { "e" } } });
        }

        [Fact]
        public void BsonBinaryWriter_Dispose_should_not_clear_its_streams_and_further_writes_should_throw_ObjectDisposedException()
        {
            using var stream = new MemoryStream();
            var writer = new BsonBinaryWriter(stream);
            writer.WriteStartDocument();
            writer.Dispose();
            writer.BaseStream.Should().BeSameAs(stream);
            writer.BsonStream.Should().NotBeNull();
            writer.Settings.Should().NotBeNull();
            Assert.Throws<ObjectDisposedException>(() => writer.WriteName("a"));
            Assert.Throws<ObjectDisposedException>(() => writer.WriteString("a"));
            Assert.Throws<ObjectDisposedException>(() => writer.Flush());
        }

        [Fact]
        public void BsonBinaryWriterContext_should_have_no_reference_members_to_annotate()
        {
            var type = InternalType("BsonBinaryWriterContext");
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.PropertyType).Where(t => !t.IsValueType).Should().BeEmpty();
        }

        // ---- BsonDocumentReader / BsonDocumentWriter / WrappingBsonWriter / ElementAppendingBsonWriter ----

        [Fact]
        public void BsonDocumentReader_constructors_should_reject_null_and_read_members_should_be_non_null()
        {
            foreach (var ctor in typeof(BsonDocumentReader).GetConstructors())
            {
                foreach (var i in Enumerable.Range(0, ctor.GetParameters().Length))
                {
                    Param(ctor, i).WriteState.Should().Be(NullabilityState.NotNull);
                }
            }
            Assert.Throws<ArgumentNullException>(() => new BsonDocumentReader(null)).ParamName.Should().Be("document");
            Assert.Throws<ArgumentNullException>(() => new BsonDocumentReader(new BsonDocument(), null)).ParamName.Should().Be("settings");

            foreach (var name in new[] { "ReadBinaryData", "ReadBytes", "ReadJavaScript", "ReadJavaScriptWithScope", "ReadRegularExpression", "ReadString", "ReadSymbol", "ReadName" })
            {
                var method = typeof(BsonDocumentReader).GetMethods().Single(m => m.Name == name && m.DeclaringType == typeof(BsonDocumentReader));
                Return(method).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Param(typeof(BsonDocumentReader).GetMethod("ReadName", new[] { typeof(INameDecoder) }), 0).WriteState.Should().Be(NullabilityState.NotNull);

            var document = new BsonDocument
            {
                { "s", "str" }, { "y", new BsonSymbol("sym") }, { "j", new BsonJavaScript("js") },
                { "w", new BsonJavaScriptWithScope("jsw", new BsonDocument()) }, { "b", new BsonBinaryData(new byte[] { 1, 2 }) },
                { "r", new BsonRegularExpression("a", "i") }
            };
            using var reader = new BsonDocumentReader(document);
            reader.ReadStartDocument();
            reader.ReadName().Should().Be("s");
            reader.ReadString().Should().Be("str");
            reader.ReadName().Should().Be("y");
            reader.ReadSymbol().Should().Be("sym");
            reader.ReadName().Should().Be("j");
            reader.ReadJavaScript().Should().Be("js");
            reader.ReadName().Should().Be("w");
            reader.ReadJavaScriptWithScope().Should().Be("jsw");
            reader.ReadStartDocument();
            reader.ReadEndDocument();
            reader.ReadName().Should().Be("b");
            reader.ReadBytes().Should().Equal(1, 2);
            reader.ReadName().Should().Be("r");
            reader.ReadRegularExpression().Pattern.Should().Be("a");
            reader.ReadEndDocument();
        }

        [Fact]
        public void BsonDocumentReader_ReadName_should_reject_null_decoder_and_bookmarks_should_restore_name_and_value()
        {
            using var reader = new BsonDocumentReader(new BsonDocument { { "a", 1 }, { "b", "x" } });
            Assert.Throws<ArgumentNullException>(() => reader.ReadName(null)).ParamName.Should().Be("nameDecoder");
            reader.ReadStartDocument();
            reader.ReadBsonType();
            var bookmark = reader.GetBookmark();
            bookmark.CurrentName.Should().Be("a"); // BsonReaderBookmark.CurrentName is nullable; set once a name has been read
            reader.ReadName().Should().Be("a");
            reader.ReadInt32().Should().Be(1);
            reader.ReadName().Should().Be("b");
            reader.ReturnToBookmark(bookmark);
            reader.ReadName().Should().Be("a");
            reader.ReadInt32().Should().Be(1);
            reader.ReadName().Should().Be("b");
            reader.ReadString().Should().Be("x");
            reader.ReadEndDocument();
        }

        [Fact]
        public void BsonDocumentReader_Dispose_should_make_further_reads_throw_ObjectDisposedException()
        {
            var reader = new BsonDocumentReader(new BsonDocument("a", 1));
            reader.ReadStartDocument();
            reader.Dispose();
            Assert.Throws<ObjectDisposedException>(() => reader.ReadName());
            Assert.Throws<ObjectDisposedException>(() => reader.ReadString());
            reader.Close(); // allowed on disposed readers
        }

        [Fact]
        public void BsonDocumentWriter_constructors_should_reject_null_and_Document_should_be_non_null()
        {
            foreach (var ctor in typeof(BsonDocumentWriter).GetConstructors())
            {
                foreach (var i in Enumerable.Range(0, ctor.GetParameters().Length))
                {
                    Param(ctor, i).WriteState.Should().Be(NullabilityState.NotNull);
                }
            }
            Prop(typeof(BsonDocumentWriter), "Document").ReadState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<ArgumentNullException>(() => new BsonDocumentWriter(null)).ParamName.Should().Be("document");
            Assert.Throws<ArgumentNullException>(() => new BsonDocumentWriter(new BsonDocument(), null)).ParamName.Should().Be("settings");

            var document = new BsonDocument();
            using var writer = new BsonDocumentWriter(document);
            writer.Document.Should().BeSameAs(document);
        }

        [Fact]
        public void BsonDocumentWriter_write_parameters_should_be_non_null_because_null_throws()
        {
            foreach (var name in new[] { "WriteBinaryData", "WriteBytes", "WriteString", "WriteSymbol", "WriteJavaScript", "WriteJavaScriptWithScope", "WriteRegularExpression", "WriteName" })
            {
                var method = typeof(BsonDocumentWriter).GetMethods().Single(m => m.Name == name && m.DeclaringType == typeof(BsonDocumentWriter));
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
            }

            Action<Action<BsonDocumentWriter>, Type> expect = (call, exception) =>
            {
                var writer = new BsonDocumentWriter(new BsonDocument());
                writer.WriteStartDocument();
                writer.WriteName("x");
                var thrown = Record.Exception(() => call(writer));
                thrown.Should().NotBeNull();
                thrown.Should().BeOfType(exception);
            };
            expect(w => w.WriteBytes(null), typeof(ArgumentNullException));
            expect(w => w.WriteBinaryData(null), typeof(ArgumentNullException));
            expect(w => w.WriteRegularExpression(null), typeof(ArgumentNullException));
            expect(w => w.WriteString(null), typeof(ArgumentNullException));
            expect(w => w.WriteSymbol(null), typeof(ArgumentNullException));
            expect(w => w.WriteJavaScript(null), typeof(ArgumentNullException));
            Assert.Throws<ArgumentNullException>(() => new BsonDocumentWriter(new BsonDocument()).WriteName(null));
        }

        [Fact]
        public void BsonDocumentWriter_should_write_scope_documents_arrays_and_report_invalid_state_without_a_name()
        {
            var document = new BsonDocument();
            using var writer = new BsonDocumentWriter(document);
            writer.WriteStartDocument();
            Assert.Throws<InvalidOperationException>(() => writer.WriteString("v")); // no name yet
            writer.WriteName("s");
            writer.WriteString("v");
            writer.WriteName("arr");
            writer.WriteStartArray();
            writer.WriteString("e");
            writer.WriteEndArray();
            writer.WriteName("w");
            writer.WriteJavaScriptWithScope("code");
            writer.WriteStartDocument();
            writer.WriteName("k");
            writer.WriteInt32(1);
            writer.WriteEndDocument();
            writer.WriteEndDocument();
            writer.State.Should().Be(BsonWriterState.Done);
            document.Should().Be(new BsonDocument { { "s", "v" }, { "arr", new BsonArray { "e" } }, { "w", new BsonJavaScriptWithScope("code", new BsonDocument("k", 1)) } });
        }

        [Fact]
        public void BsonDocumentWriter_WriteJavaScriptWithScope_null_code_should_throw_ArgumentNullException_when_the_scope_ends()
        {
            using var writer = new BsonDocumentWriter(new BsonDocument());
            writer.WriteStartDocument();
            writer.WriteName("w");
            writer.WriteJavaScriptWithScope(null); // accepted here ...
            writer.WriteStartDocument();
            Assert.Throws<ArgumentNullException>(() => writer.WriteEndDocument()); // ... and rejected only here
        }

        [Fact]
        public void BsonDocumentWriter_Close_and_Dispose_should_make_further_writes_throw()
        {
            var writer = new BsonDocumentWriter(new BsonDocument());
            writer.WriteStartDocument();
            writer.Close();
            Assert.Throws<InvalidOperationException>(() => writer.WriteName("a"));
            writer.Dispose();
            Assert.Throws<ObjectDisposedException>(() => writer.WriteName("a"));
            Assert.Throws<ObjectDisposedException>(() => writer.WriteString("a"));
            Assert.Throws<ObjectDisposedException>(() => writer.Flush());
            writer.Document.Should().NotBeNull();
        }

        [Fact]
        public void WrappingBsonWriter_should_reject_null_wrapped_and_expose_non_null_members()
        {
            foreach (var ctor in typeof(WrappingBsonWriter).GetConstructors())
            {
                Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            }
            Prop(typeof(WrappingBsonWriter), "Wrapped").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(WrappingBsonWriter), "Settings").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "WriteBinaryData", "WriteBytes", "WriteString", "WriteSymbol", "WriteJavaScript", "WriteJavaScriptWithScope", "WriteRegularExpression", "WriteName", "WriteRawBsonArray", "WriteRawBsonDocument", "PushElementNameValidator", "PushSettings" })
            {
                var method = typeof(WrappingBsonWriter).GetMethod(name);
                Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull, name);
            }

            Assert.Throws<ArgumentNullException>(() => new TestWrappingBsonWriter(null)).ParamName.Should().Be("wrapped");

            var inner = new BsonDocumentWriter(new BsonDocument());
            var wrapper = new TestWrappingBsonWriter(inner);
            wrapper.Wrapped.Should().BeSameAs(inner);
            wrapper.Settings.Should().BeSameAs(inner.Settings);
            wrapper.WriteStartDocument();
            wrapper.WriteName("x");
            Assert.Throws<ArgumentNullException>(() => wrapper.WriteString(null)); // the wrapper passes the argument straight through to the wrapped writer
        }

        [Fact]
        public void WrappingBsonWriter_Dispose_should_dispose_the_wrapped_writer_and_further_use_should_throw_ObjectDisposedException()
        {
            var inner = new BsonDocumentWriter(new BsonDocument());
            var wrapper = new TestWrappingBsonWriter(inner);
            wrapper.Dispose();
            Assert.Throws<ObjectDisposedException>(() => wrapper.Wrapped);
            Assert.Throws<ObjectDisposedException>(() => wrapper.Settings);
            Assert.Throws<ObjectDisposedException>(() => wrapper.WriteStartDocument());
            Assert.Throws<ObjectDisposedException>(() => inner.WriteStartDocument());
        }

        [Fact]
        public void ElementAppendingBsonWriter_should_reject_null_elements_accept_null_configurator_and_append_elements()
        {
            var ctor = typeof(ElementAppendingBsonWriter).GetConstructors().Single();
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 1).WriteState.Should().Be(NullabilityState.NotNull);
            Param(ctor, 2).WriteState.Should().Be(NullabilityState.Nullable);

            var wrapped = new BsonDocument();
            Assert.Throws<ArgumentNullException>(() => new ElementAppendingBsonWriter(new BsonDocumentWriter(wrapped), null, null)).ParamName.Should().Be("elements");
            Assert.Throws<ArgumentNullException>(() => new ElementAppendingBsonWriter(null, new BsonElement[0], null)).ParamName.Should().Be("wrapped");

            using var writer = new ElementAppendingBsonWriter(new BsonDocumentWriter(wrapped), new[] { new BsonElement("extra", 2) }, null); // null configurator means no settings changes
            writer.WriteStartDocument();
            writer.WriteName("a");
            writer.WriteInt32(1);
            writer.WriteEndDocument();
            wrapped.Should().Be(new BsonDocument { { "a", 1 }, { "extra", 2 } });
        }

        [Fact]
        public void JsonReader_constructors_should_reject_null_and_read_members_should_be_non_null()
        {
            foreach (var ctor in typeof(JsonReader).GetConstructors())
            {
                foreach (var index in Enumerable.Range(0, ctor.GetParameters().Length))
                {
                    Param(ctor, index).WriteState.Should().Be(NullabilityState.NotNull, $"{ctor} parameter {index}");
                }
            }
            Assert.Throws<ArgumentNullException>(() => new JsonReader((string)null));
            Assert.Throws<ArgumentNullException>(() => new JsonReader((TextReader)null));
            Assert.Throws<ArgumentNullException>(() => new JsonReader("{}", null));
            Assert.Throws<ArgumentNullException>(() => new JsonReader(new StringReader("{}"), null));

            foreach (var name in new[] { "ReadString", "ReadSymbol", "ReadJavaScript", "ReadJavaScriptWithScope", "ReadBytes", "ReadBinaryData", "ReadRegularExpression" })
            {
                Return(Method(typeof(JsonReader), name, Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Return(Method(typeof(JsonReader), "ReadName", typeof(INameDecoder))).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(JsonReader), "ReadName", typeof(INameDecoder)), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Return(Method(typeof(JsonReader), "GetBookmark", Type.EmptyTypes)).ReadState.Should().Be(NullabilityState.NotNull);
            Param(Method(typeof(JsonReader), "ReturnToBookmark", typeof(BsonReaderBookmark)), 0).WriteState.Should().Be(NullabilityState.NotNull);

            using var reader = new JsonReader("{ s : \"text\", y : { \"$symbol\" : \"sym\" }, j : { \"$code\" : \"x = 1\" }, b : BinData(0, \"AQI=\"), r : /ab/i }");
            reader.ReadStartDocument();
            reader.ReadName(Utf8NameDecoder.Instance).Should().Be("s");
            reader.ReadString().Should().Be("text");
            reader.ReadName().Should().Be("y");
            reader.ReadSymbol().Should().Be("sym");
            reader.ReadName().Should().Be("j");
            reader.ReadJavaScript().Should().Be("x = 1");
            reader.ReadName().Should().Be("b");
            reader.ReadBinaryData().Bytes.Should().Equal(1, 2);
            reader.ReadName().Should().Be("r");
            reader.ReadRegularExpression().Should().Be(new BsonRegularExpression("ab", "i"));
            reader.ReadEndDocument();
            reader.IsAtEndOfFile().Should().BeTrue();
        }

        [Fact]
        public void JsonReader_ReadName_should_reject_null_decoder_and_bookmarks_should_restore_name_and_value()
        {
            using var reader = new JsonReader("{ a : 1, b : [ 2, 3 ] }");
            Assert.Throws<ArgumentNullException>(() => reader.ReadName((INameDecoder)null));
            reader.ReadStartDocument();
            reader.ReadBsonType();
            var bookmark = reader.GetBookmark();
            reader.ReadName().Should().Be("a");
            reader.ReadInt32().Should().Be(1);
            reader.ReadName().Should().Be("b");
            reader.ReadStartArray();
            reader.ReadInt32().Should().Be(2);

            reader.ReturnToBookmark(bookmark);

            reader.ReadName().Should().Be("a");
            reader.ReadInt32().Should().Be(1);
            reader.ReadName().Should().Be("b");
        }

        [Fact]
        public void JsonReader_reading_a_value_of_the_wrong_type_should_throw_InvalidOperationException_and_Dispose_should_make_reads_throw_ObjectDisposedException()
        {
            // pins the CurrentValue invariant: a typed read never runs unless the matching value was parsed
            using var reader = new JsonReader("{ a : null, b : undefined }");
            reader.ReadStartDocument();
            reader.ReadBsonType();
            Assert.Throws<InvalidOperationException>(() => reader.ReadString());
            reader.ReadNull();
            reader.ReadName().Should().Be("b");
            Assert.Throws<InvalidOperationException>(() => reader.ReadInt32());
            reader.ReadUndefined();
            reader.ReadEndDocument();

            var disposed = new JsonReader("{ a : 1 }");
            disposed.Dispose();
            Assert.Throws<ObjectDisposedException>(() => disposed.ReadStartDocument());
        }

        [Fact]
        public void JsonToken_members_should_be_non_null_and_values_come_from_the_scanner()
        {
            Prop(typeof(JsonToken), "Lexeme").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var name in new[] { "DateTimeValue", "RegularExpressionValue", "StringValue" })
            {
                Prop(typeof(JsonToken), name).ReadState.Should().Be(NullabilityState.NotNull, name);
            }
            Prop(typeof(RegularExpressionJsonToken), "RegularExpressionValue").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(StringJsonToken), "StringValue").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(DateTimeJsonToken), "DateTimeValue").ReadState.Should().Be(NullabilityState.NotNull);
            foreach (var ctor in new[] { typeof(JsonToken), typeof(DateTimeJsonToken), typeof(RegularExpressionJsonToken), typeof(StringJsonToken), typeof(Int32JsonToken) }.Select(t => t.GetConstructors().Single()))
            {
                foreach (var (parameter, index) in ctor.GetParameters().Select((p, i) => (p, i)).Where(t => !t.p.ParameterType.IsValueType))
                {
                    Param(ctor, index).WriteState.Should().Be(NullabilityState.NotNull, $"{ctor.DeclaringType.Name}.{parameter.Name}");
                }
            }

            var stringToken = JsonScanner.GetNextToken(new JsonBuffer("\"abc\""));
            stringToken.Type.Should().Be(JsonTokenType.String);
            stringToken.Lexeme.Should().Be("\"abc\"");
            stringToken.StringValue.Should().Be("abc");
            var regexToken = JsonScanner.GetNextToken(new JsonBuffer("/ab/i"));
            regexToken.Lexeme.Should().Be("/ab/i");
            regexToken.RegularExpressionValue.Should().Be(new BsonRegularExpression("/ab/i"));
            JsonScanner.GetNextToken(new JsonBuffer("")).Lexeme.Should().Be("<eof>");
            JsonScanner.GetNextToken(new JsonBuffer("12")).Int32Value.Should().Be(12);

            // value properties of other token types are not null, they throw
            Assert.Throws<NotSupportedException>(() => new JsonToken(JsonTokenType.Comma, ",").StringValue);
            Assert.Throws<NotSupportedException>(() => stringToken.RegularExpressionValue);
            Assert.Throws<NotSupportedException>(() => stringToken.DateTimeValue);
        }

        [Fact]
        public void JsonScanner_GetNextToken_should_return_non_null_tokens_and_reject_null_buffers()
        {
            Return(typeof(JsonScanner).GetMethod("GetNextToken")).ReadState.Should().Be(NullabilityState.NotNull);
            Param(typeof(JsonScanner).GetMethod("GetNextToken"), 0).WriteState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<NullReferenceException>(() => JsonScanner.GetNextToken(null));
        }

        [Fact]
        public void JsonConvert_parse_helpers_should_take_non_null_strings_and_reject_null_with_ArgumentNullException()
        {
            var parsers = typeof(JsonConvert).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name.StartsWith("To") && m.Name != "ToString" && m.GetParameters().Single().ParameterType == typeof(string))
                .ToList();
            parsers.Select(m => m.Name).Should().Contain(new[] { "ToBoolean", "ToDateTime", "ToDateTimeOffset", "ToDecimal", "ToDecimal128", "ToDouble", "ToInt16", "ToInt32", "ToInt64", "ToSingle", "ToUInt16", "ToUInt32", "ToUInt64" });
            foreach (var parser in parsers)
            {
                Param(parser, 0).WriteState.Should().Be(NullabilityState.NotNull, parser.Name);
                var exception = Assert.Throws<TargetInvocationException>(() => parser.Invoke(null, new object[] { null }));
                // Decimal128.Parse(null) throws FormatException (unchanged by the annotation pass); every other parser throws ArgumentNullException
                exception.InnerException.Should().BeOfType(parser.Name == "ToDecimal128" ? typeof(FormatException) : typeof(ArgumentNullException), parser.Name);
            }

            JsonConvert.ToInt32("42").Should().Be(42);
            JsonConvert.ToDouble("1.5").Should().Be(1.5);
            JsonConvert.ToBoolean("true").Should().BeTrue();
            JsonConvert.ToDateTime("2020-01-02T03:04:05Z").Should().Be(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        }

        [Fact]
        public void JsonConvert_ToString_overloads_should_return_non_null()
        {
            var toStrings = typeof(JsonConvert).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "ToString").ToList();
            toStrings.Should().NotBeEmpty();
            foreach (var toString in toStrings)
            {
                toString.GetParameters().Single().ParameterType.IsValueType.Should().BeTrue(toString.ToString()); // no overload takes a reference type, so there is no null input to tolerate
                Return(toString).ReadState.Should().Be(NullabilityState.NotNull, toString.ToString());
            }
            JsonConvert.ToString(true).Should().Be("true");
            JsonConvert.ToString(12).Should().Be("12");
            JsonConvert.ToString(1.5).Should().Be("1.5");
        }

        [Fact]
        public void JsonWriter_constructors_should_reject_null_and_expose_non_null_members()
        {
            foreach (var ctor in typeof(JsonWriter).GetConstructors())
            {
                foreach (var index in Enumerable.Range(0, ctor.GetParameters().Length))
                {
                    Param(ctor, index).WriteState.Should().Be(NullabilityState.NotNull, $"{ctor} parameter {index}");
                }
            }
            Prop(typeof(JsonWriter), "BaseTextWriter").ReadState.Should().Be(NullabilityState.NotNull);
            Prop(typeof(JsonWriter), "Settings", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ReadState.Should().Be(NullabilityState.NotNull);
            Assert.Throws<ArgumentNullException>(() => new JsonWriter(null)).ParamName.Should().Be("writer");
            Assert.Throws<ArgumentNullException>(() => new JsonWriter(new StringWriter(), null)).ParamName.Should().Be("settings");

            var textWriter = new StringWriter();
            using var writer = new JsonWriter(textWriter);
            writer.BaseTextWriter.Should().BeSameAs(textWriter);
            writer.Settings.Should().NotBeNull();
        }

        [Fact]
        public void JsonWriter_write_parameters_should_be_non_null_and_null_arguments_should_throw()
        {
            foreach (var name in new[] { "WriteBinaryData", "WriteBytes", "WriteString", "WriteSymbol", "WriteJavaScript", "WriteJavaScriptWithScope", "WriteRegularExpression", "WriteName" })
            {
                Param(typeof(JsonWriter).GetMethod(name), 0).WriteState.Should().Be(NullabilityState.NotNull, name);
            }

            Assert.Throws<NullReferenceException>(() => new JsonWriter(new StringWriter()).WriteBinaryData(null));
            Assert.Throws<NullReferenceException>(() => new JsonWriter(new StringWriter()).WriteRegularExpression(null));
            Assert.Throws<NullReferenceException>(() => new JsonWriter(new StringWriter()).WriteString(null));
            Assert.Throws<NullReferenceException>(() => new JsonWriter(new StringWriter()).WriteSymbol(null));
            Assert.Throws<NullReferenceException>(() => new JsonWriter(new StringWriter()).WriteJavaScript(null));
            using var writer = new JsonWriter(new StringWriter());
            writer.WriteStartDocument();
            Assert.Throws<ArgumentNullException>(() => writer.WriteName(null));
        }

        [Fact]
        public void JsonWriter_should_write_nested_values_with_and_without_indentation_and_with_null_indent_and_newline_strings()
        {
            string Write(JsonWriterSettings settings)
            {
                var textWriter = new StringWriter();
                using (var writer = new JsonWriter(textWriter, settings))
                {
                    writer.WriteStartDocument();
                    writer.WriteName("a");
                    writer.WriteInt32(1);
                    writer.WriteName("b");
                    writer.WriteStartArray();
                    writer.WriteString("x");
                    writer.WriteStartDocument();
                    writer.WriteName("c");
                    writer.WriteBoolean(true);
                    writer.WriteEndDocument();
                    writer.WriteEndArray();
                    writer.WriteName("code");
                    writer.WriteJavaScriptWithScope("f()");
                    writer.WriteStartDocument();
                    writer.WriteName("s");
                    writer.WriteNull();
                    writer.WriteEndDocument();
                    writer.WriteEndDocument();
                }
                return textWriter.ToString();
            }

            Write(new JsonWriterSettings()).Should().Be("{ \"a\" : 1, \"b\" : [\"x\", { \"c\" : true }], \"code\" : { \"$code\" : \"f()\", \"$scope\" : { \"s\" : null } } }");
            Write(new JsonWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\n" }).Should().Be("{\n  \"a\" : 1,\n  \"b\" : [\"x\", {\n      \"c\" : true\n    }],\n  \"code\" : {\n    \"$code\" : \"f()\",\n    \"$scope\" : {\n      \"s\" : null\n    }\n  }\n}");
            // null indent/newline strings are written as nothing
            Write(new JsonWriterSettings { Indent = true, IndentChars = null, NewLineChars = null }).Should().Be("{\"a\" : 1,\"b\" : [\"x\", {\"c\" : true}],\"code\" : {\"$code\" : \"f()\",\"$scope\" : {\"s\" : null}}}");
        }

        [Fact]
        public void JsonWriter_Close_and_Dispose_should_make_further_writes_throw_and_writing_without_a_name_should_report_invalid_state()
        {
            // pins the Context invariant: writes after Close are rejected by the state check before the context is read
            var closed = new JsonWriter(new StringWriter());
            closed.Close();
            closed.State.Should().Be(BsonWriterState.Closed);
            Assert.Throws<InvalidOperationException>(() => closed.WriteStartDocument());
            Assert.Throws<InvalidOperationException>(() => closed.WriteInt32(1));
            closed.Close(); // Close is idempotent

            var disposed = new JsonWriter(new StringWriter());
            disposed.Dispose();
            Assert.Throws<ObjectDisposedException>(() => disposed.WriteStartDocument());
            Assert.Throws<ObjectDisposedException>(() => disposed.Flush());

            using var writer = new JsonWriter(new StringWriter());
            writer.WriteStartDocument();
            Assert.Throws<InvalidOperationException>(() => writer.WriteInt32(1)); // State is Name, a name must come first
        }

        [Fact]
        public void JsonWriter_WriteEndArray_at_the_top_level_should_throw_before_the_context_is_lost()
        {
            // pins the Context invariant comment: base.WriteEndArray rejects the call (empty validator stack) before the TopLevel context's parent is read
            using var writer = new JsonWriter(new StringWriter());
            writer.WriteInt32(1);
            Assert.Throws<InvalidOperationException>(() => writer.WriteEndArray());

            // with an extra validator pushed the base call succeeds, the context becomes null and the old NullReferenceException is unchanged
            using var forced = new JsonWriter(new StringWriter());
            forced.PushElementNameValidator(NoOpElementNameValidator.Instance);
            forced.WriteInt32(1);
            Assert.Throws<NullReferenceException>(() => forced.WriteEndArray());
        }

        private sealed class TestWrappingBsonWriter : WrappingBsonWriter
        {
            public TestWrappingBsonWriter(IBsonWriter wrapped) : base(wrapped) { }
        }
    }
}
#endif
