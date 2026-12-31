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
using System.Reflection;

namespace MongoDB.Driver.Linq.Linq3Implementation.Reflection
{
    internal static class ListMethod
    {
        public static bool IsExistsMethod(MethodInfo method)
            =>
                method.DeclaringType is var declaringType &&
                declaringType!.IsConstructedGenericType && // invariant: a method of a C#-compiled expression tree always has a declaring type (only module-level methods have none); exception: a hand-built tree calling a module-level method throws NullReferenceException here as before
                declaringType.GetGenericTypeDefinition() == typeof(List<>) &&
                declaringType.GetGenericArguments() is var genericArguments &&
                genericArguments.Length == 1 &&
                genericArguments[0] is var T &&
                method.IsPublic &&
                method.IsStatic == false &&
                method.ReturnType == typeof(bool) &&
                method.GetParameters() is var parameters &&
                parameters.Length == 1 &&
                parameters[0].ParameterType == typeof(Predicate<>).MakeGenericType(T);
    }
}
