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
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Options;
using MongoDB.Bson.Serialization.Serializers;

namespace MongoDB.Driver.Linq.Linq3Implementation.Serializers;

internal static class DictionaryValueCollectionSerializer
{
    public static IBsonSerializer Create(IBsonSerializer keySerializer, IBsonSerializer valueSerializer)
    {
        var keyType = keySerializer.ValueType;
        var valueType = valueSerializer.ValueType;
        var serializerType = typeof(DictionaryValueCollectionSerializer<,>).MakeGenericType(keyType, valueType);
        return (IBsonSerializer)Activator.CreateInstance(serializerType, [keySerializer, valueSerializer])!; // invariant: DictionaryValueCollectionSerializer<TKey, TValue> is a closed generic class, and Activator.CreateInstance returns null only for Nullable<T>
    }
}

internal class DictionaryValueCollectionSerializer<TKey, TValue> : SerializerBase<Dictionary<TKey, TValue>.ValueCollection>, IBsonArraySerializer
    where TKey : notnull
{
    private readonly IBsonSerializer<Dictionary<TKey, TValue>?> _dictionarySerializer;
    private readonly IBsonSerializer<TValue> _wrappedValueSerializer;

    public DictionaryValueCollectionSerializer(IBsonSerializer<TKey> keySerializer, IBsonSerializer<TValue> valueSerializer)
    {
        _dictionarySerializer = (IBsonSerializer<Dictionary<TKey, TValue>?>)DictionarySerializer.Create(DictionaryRepresentation.ArrayOfDocuments, keySerializer, valueSerializer);
        _wrappedValueSerializer = (IBsonSerializer<TValue>)KeyValuePairWrappedValueSerializer.Create(keySerializer, valueSerializer);
    }

    public override Dictionary<TKey, TValue>.ValueCollection Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        var dictionary = _dictionarySerializer.Deserialize(context, args);
        return dictionary!.Values; // invariant: Values is translated from a dictionary rendered as an array of { k, v } documents; exception: a null dictionary (BSON null) deserializes to null and throws NullReferenceException here as before
    }

    public bool TryGetItemSerializationInfo([NotNullWhen(true)] out BsonSerializationInfo? serializationInfo)
    {
        serializationInfo = new BsonSerializationInfo(null, _wrappedValueSerializer, typeof(TValue));
        return true;
    }
}
