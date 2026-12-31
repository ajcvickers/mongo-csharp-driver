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

#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver.Core.Misc;

namespace MongoDB.Driver.Linq.Linq3Implementation.Serializers
{
    internal interface IWrappedValueSerializer : IBsonSerializer
    {
        string FieldName { get; }
        IBsonSerializer ValueSerializer { get; }
    }

    internal class WrappedValueSerializer<TValue> : SerializerBase<TValue>, IWrappedValueSerializer, IBsonArraySerializer, IBsonDocumentSerializer
    {
        private readonly string _fieldName;
        private readonly IBsonSerializer<TValue> _valueSerializer;

        public WrappedValueSerializer(string fieldName, IBsonSerializer<TValue> valueSerializer)
        {
            _fieldName = Ensure.IsNotNull(fieldName, nameof(fieldName));
            _valueSerializer = Ensure.IsNotNull(valueSerializer, nameof(valueSerializer));
        }

        public string FieldName => _fieldName;

        public IBsonSerializer<TValue> ValueSerializer => _valueSerializer;

        IBsonSerializer IWrappedValueSerializer.ValueSerializer => _valueSerializer;

        public override TValue Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        {
            TValue value;
            var reader = context.Reader;
            reader.ReadStartDocument();
            if (reader.ReadBsonType() == BsonType.EndOfDocument)
            {
                value = default!; // invariant: none (deliberate, unchanged): an empty { } document deserializes to default(TValue), which MaxAsync/MinAsync return as null
            }
            else
            {
                reader.ReadName(_fieldName);
                value = _valueSerializer.Deserialize(context);
            }
            reader.ReadEndDocument();
            return value;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            if (object.ReferenceEquals(obj, null)) { return false; }
            if (object.ReferenceEquals(this, obj)) { return true; }
            return
                base.Equals(obj) &&
                obj is WrappedValueSerializer<TValue> other &&
                object.Equals(_fieldName, other._fieldName) &&
                object.Equals(_valueSerializer, other._valueSerializer);
        }

        /// <inheritdoc/>
        public override int GetHashCode() => 0;

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, TValue value)
        {
            var writer = context.Writer;
            writer.WriteStartDocument();
            writer.WriteName(_fieldName);
            _valueSerializer.Serialize(context, value);
            writer.WriteEndDocument();
        }

        public bool TryGetItemSerializationInfo([NotNullWhen(true)] out BsonSerializationInfo? serializationInfo)
        {
            throw new InvalidOperationException();
        }

        public bool TryGetMemberSerializationInfo(string memberName, [NotNullWhen(true)] out BsonSerializationInfo? serializationInfo)
        {
            if (_valueSerializer is IBsonDocumentSerializer documentSerializer)
            {
                if (documentSerializer.TryGetMemberSerializationInfo(memberName, out serializationInfo))
                {
                    serializationInfo = BsonSerializationInfo.CreateWithPath(
                        [_fieldName, serializationInfo.ElementName!], // invariant: TryGetMemberSerializationInfo returned true, and the in-repo IBsonDocumentSerializers return either member infos with an element name (only item infos are built without one) or path infos (a nested WrappedValueSerializer), whose ElementName getter throws InvalidOperationException before this line completes; exception: a third-party serializer returning an unnamed member info puts a null element into the path, as before
                        serializationInfo.Serializer,
                        serializationInfo.NominalType);
                    return true;
                }

                return false;
            }

            throw new InvalidOperationException();
        }
    }

    internal static class WrappedValueSerializer
    {
        public static IWrappedValueSerializer Create(string fieldName, IBsonSerializer valueSerializer)
        {
            var valueType = valueSerializer.ValueType;
            var wrappedValueSerializerType = typeof(WrappedValueSerializer<>).MakeGenericType(valueType);
            return (IWrappedValueSerializer)Activator.CreateInstance(wrappedValueSerializerType, fieldName, valueSerializer)!; // invariant: WrappedValueSerializer<TValue> is a closed generic class, and Activator.CreateInstance returns null only for Nullable<T>
        }
    }
}
