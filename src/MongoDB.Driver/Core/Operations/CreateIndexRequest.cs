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
using MongoDB.Bson;
using MongoDB.Driver.Core.Misc;

namespace MongoDB.Driver.Core.Operations
{
    internal sealed class CreateIndexRequest
    {
        public CreateIndexRequest(BsonDocument keys)
        {
            Keys = Ensure.IsNotNull(keys, nameof(keys));
        }

        public BsonDocument? AdditionalOptions { get; set; }
        public bool? Background { get; set; }
        public int? Bits { get; set; }
        public Collation? Collation { get; set; }
        public string? DefaultLanguage { get; set; }
        public TimeSpan? ExpireAfter { get; set; }
        public bool? Hidden { get; set; }
        public string? LanguageOverride { get; set; }
        public BsonDocument Keys { get; }
        public double? Max { get; set; }
        public double? Min { get; set; }
        public string? Name { get; set; }
        public BsonDocument? PartialFilterExpression { get; set; }
        public bool? Sparse { get; set; }
        public int? SphereIndexVersion { get; set; }
        public BsonDocument? StorageEngine { get; set; }
        public int? TextIndexVersion { get; set; }
        public bool? Unique { get; set; }
        public int? Version { get; set; }
        public BsonDocument? Weights { get; set; }
        public BsonDocument? WildcardProjection { get; set; }

        public string GetIndexName()
        {
            if (Name != null)
            {
                return Name;
            }

            if (AdditionalOptions != null)
            {
                BsonValue? name;
                if (AdditionalOptions.TryGetValue("name", out name))
                {
                    return name.AsString;
                }
            }

            return IndexNameHelper.GetIndexName(Keys);
        }

        public BsonDocument CreateIndexDocument()
        {
            var document = new BsonDocument
            {
                { "key", Keys },
                { "name", GetIndexName() },
                { "background", () => Background!.Value, Background.HasValue }, // invariant: Add invokes the factory only when its condition (Background.HasValue) is true
                { "bits", () => Bits!.Value, Bits.HasValue }, // invariant: Add invokes the factory only when its condition (Bits.HasValue) is true
                { "collation", () => Collation!.ToBsonDocument(), Collation != null }, // invariant: Add invokes the factory only when its condition (Collation != null) is true
                { "default_language", () => DefaultLanguage!, DefaultLanguage != null }, // invariant: Add invokes the factory only when its condition (DefaultLanguage != null) is true
                { "expireAfterSeconds", () => ExpireAfter!.Value.TotalSeconds, ExpireAfter.HasValue }, // invariant: Add invokes the factory only when its condition (ExpireAfter.HasValue) is true
                { "hidden", () => Hidden!.Value, Hidden.HasValue }, // invariant: Add invokes the factory only when its condition (Hidden.HasValue) is true
                { "language_override", () => LanguageOverride!, LanguageOverride != null }, // invariant: Add invokes the factory only when its condition (LanguageOverride != null) is true
                { "max", () => Max!.Value, Max.HasValue }, // invariant: Add invokes the factory only when its condition (Max.HasValue) is true
                { "min", () => Min!.Value, Min.HasValue }, // invariant: Add invokes the factory only when its condition (Min.HasValue) is true
                { "partialFilterExpression", PartialFilterExpression, PartialFilterExpression != null },
                { "sparse", () => Sparse!.Value, Sparse.HasValue }, // invariant: Add invokes the factory only when its condition (Sparse.HasValue) is true
                { "2dsphereIndexVersion", () => SphereIndexVersion!.Value, SphereIndexVersion.HasValue }, // invariant: Add invokes the factory only when its condition (SphereIndexVersion.HasValue) is true
                { "storageEngine", () => StorageEngine!, StorageEngine != null }, // invariant: Add invokes the factory only when its condition (StorageEngine != null) is true
                { "textIndexVersion", () => TextIndexVersion!.Value, TextIndexVersion.HasValue }, // invariant: Add invokes the factory only when its condition (TextIndexVersion.HasValue) is true
                { "unique", () => Unique!.Value, Unique.HasValue }, // invariant: Add invokes the factory only when its condition (Unique.HasValue) is true
                { "v", () => Version!.Value, Version.HasValue }, // invariant: Add invokes the factory only when its condition (Version.HasValue) is true
                { "weights", () => Weights!, Weights != null }, // invariant: Add invokes the factory only when its condition (Weights != null) is true
                { "wildcardProjection", WildcardProjection, WildcardProjection != null }
            };

            if (AdditionalOptions != null)
            {
                document.Merge(AdditionalOptions, overwriteExistingElements: false);
            }
            return document;
        }
    }
}
