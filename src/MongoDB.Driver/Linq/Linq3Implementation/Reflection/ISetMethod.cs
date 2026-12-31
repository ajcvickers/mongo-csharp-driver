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

using System.Collections.Generic;
using System.Reflection;
using MongoDB.Driver.Linq.Linq3Implementation.Misc;

namespace MongoDB.Driver.Linq.Linq3Implementation.Reflection
{
    internal static class ISetMethod
    {
        public static bool IsSetEqualsMethod(MethodInfo method)
        {
            // many types implement a SetEquals method but the declaringType should always implement ISet<T>
            var declaringType = method.DeclaringType!; // invariant: a method of a C#-compiled expression tree always has a declaring type (only module-level methods have none); exception: a hand-built tree calling a module-level method throws NullReferenceException from ImplementsISet as before
            return
                declaringType.ImplementsISet(out var itemType) &&
                method.IsPublic &&
                !method.IsStatic &&
                method.ReturnType == typeof(bool) &&
                method.Name == "SetEquals" &&
                method.GetParameters() is var parameters &&
                parameters.Length == 1 &&
                parameters[0] is var otherParameter &&
                otherParameter.ParameterType == typeof(IEnumerable<>).MakeGenericType(itemType);
        }
    }
}
