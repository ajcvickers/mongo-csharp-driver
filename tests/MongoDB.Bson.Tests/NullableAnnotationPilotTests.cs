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

#if NET6_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
using Xunit;

namespace MongoDB.Bson.Tests
{
    // Pilot check for the nullable rollout: annotations written in the library must be visible
    // to consumers through reflection (NullabilityInfoContext is not available on net472).
    public class NullableAnnotationPilotTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        [Fact]
        public void BsonNull_Equals_object_parameter_should_be_nullable()
        {
            var method = typeof(BsonNull).GetMethod("Equals", new[] { typeof(object) });

            var info = __context.Create(method.GetParameters()[0]);

            info.WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonNull_equality_operator_parameters_should_be_nullable()
        {
            var method = typeof(BsonNull).GetMethod("op_Equality", new[] { typeof(BsonNull), typeof(BsonNull) });

            foreach (var parameter in method.GetParameters())
            {
                __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            }
        }

        [Fact]
        public void ObjectId_TryParse_string_parameter_should_be_nullable_and_NotNullWhen_true()
        {
            var method = typeof(ObjectId).GetMethod("TryParse", new[] { typeof(string), typeof(ObjectId).MakeByRefType() });
            var parameter = method.GetParameters()[0];

            __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            parameter.GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();
        }
    }
}
#endif
