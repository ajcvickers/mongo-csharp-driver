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

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace MongoDB.Driver.Linq.Linq3Implementation.Misc
{
    internal static class DocumentSerializerHelper
    {
        public static bool AreMembersRepresentedAsFields(IBsonSerializer serializer, [NotNullWhen(true)] out IBsonDocumentSerializer? documentSerializer)
        {
            if (serializer is IDiscriminatedInterfaceSerializer discriminatedInterfaceSerializer)
            {
                return AreMembersRepresentedAsFields(discriminatedInterfaceSerializer.InterfaceSerializer, out documentSerializer);
            }

            if (serializer is IDowncastingSerializer downcastingSerializer)
            {
                return AreMembersRepresentedAsFields(downcastingSerializer.DerivedSerializer, out documentSerializer);
            }

            if (serializer is IImpliedImplementationInterfaceSerializer impliedImplementationSerializer)
            {
                return AreMembersRepresentedAsFields(impliedImplementationSerializer.ImplementationSerializer, out documentSerializer);
            }

            if (serializer is IBsonDictionarySerializer)
            {
                documentSerializer = null;
                return false;
            }

            if (serializer is IKeyValuePairSerializer keyValuePairSerializer)
            {
                if (keyValuePairSerializer.Representation == BsonType.Document)
                {
                    documentSerializer = (IBsonDocumentSerializer)keyValuePairSerializer;
                    return true;
                }
                else
                {
                    documentSerializer = null;
                    return false;
                }
            }

            // for backward compatibility assume that any remaining implementers of IBsonDocumentSerializer represent members as fields
            if (serializer is IBsonDocumentSerializer tempDocumentSerializer)
            {
                documentSerializer = tempDocumentSerializer;
                return true;
            }

            documentSerializer = null;
            return false;
        }

        public static MemberSerializationInfo GetMemberSerializationInfo(Expression expression, IBsonSerializer serializer, string memberName)
        {
            if (!AreMembersRepresentedAsFields(serializer, out var documentSerializer))
            {
                throw new ExpressionNotSupportedException(expression, because: $"serializer for {serializer.ValueType} does not represent members as fields.");
            }

            if (!(documentSerializer.TryGetMemberSerializationInfo(memberName, out BsonSerializationInfo? serializationInfo)))
            {
                throw new ExpressionNotSupportedException(expression, because: $"serializer for {serializer.ValueType} does not have a member named {memberName}.");
            }

            if (serializationInfo.ElementPath == null)
            {
                return new MemberSerializationInfo(serializationInfo.ElementName!, serializationInfo.Serializer); // invariant: ElementPath is null, so this is a member info, and the in-repo IBsonDocumentSerializers return member infos with an element name (only item infos are built without one); exception: a third-party serializer returning an unnamed member info throws ArgumentNullException from the MemberSerializationInfo constructor as before
            }
            else
            {
                return new MemberSerializationInfo(serializationInfo.ElementPath, serializationInfo.Serializer);
            }
        }
    }
}
