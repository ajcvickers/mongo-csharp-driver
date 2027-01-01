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

using MongoDB.Bson;
using MongoDB.Driver.Linq.Linq3Implementation.Ast.Visitors;

namespace MongoDB.Driver.Linq.Linq3Implementation.Ast.Stages
{
    internal sealed class AstCollStatsStageCount
    {
        public BsonDocument Render() => new BsonDocument();
    }

    internal sealed class AstCollStatsStageLatencyStats
    {
        private readonly bool? _histograms;

        private AstCollStatsStageLatencyStats(bool? histograms)
        {
            _histograms = histograms;
        }

        public bool? Histograms => _histograms;

        public BsonDocument Render()
        {
            return
                new BsonDocument
                {
                    { "histograms", () => _histograms!.Value, _histograms.HasValue } // invariant: Add invokes the factory only when its condition (_histograms.HasValue) is true
                };
        }
    }

    internal sealed class AstCollStatsStageQueryExecStats
    {
        public BsonDocument Render() => new BsonDocument();
    }

    internal sealed class AstCollStatsStageStorageStats
    {
        private readonly int? _scale;

        public AstCollStatsStageStorageStats(int? scale)
        {
            _scale = scale;
        }

        public int? Scale => _scale;

        public BsonDocument Render()
        {
            return
                new BsonDocument
                {
                    { "scale", () => _scale!.Value, _scale.HasValue } // invariant: Add invokes the factory only when its condition (_scale.HasValue) is true
                };
        }
    }

    internal sealed class AstCollStatsStage : AstStage
    {
        private readonly AstCollStatsStageCount? _count;
        private readonly AstCollStatsStageLatencyStats? _latencyStats;
        private readonly AstCollStatsStageQueryExecStats? _queryExecStats;
        private readonly AstCollStatsStageStorageStats? _storageStats;

        public AstCollStatsStage(
            AstCollStatsStageLatencyStats? latencyStats = null,
            AstCollStatsStageStorageStats? storageStats = null,
            AstCollStatsStageCount? count = null,
            AstCollStatsStageQueryExecStats? queryExecStats = null)
        {
            _latencyStats = latencyStats; // can be null
            _storageStats = storageStats; // can be null
            _count = count; // can be null
            _queryExecStats = queryExecStats; // can be null
        }

        public new AstCollStatsStageCount? Count => _count;
        public AstCollStatsStageLatencyStats? LatencyStats => _latencyStats;
        public override AstNodeType NodeType => AstNodeType.CollStatsStage;
        public AstCollStatsStageQueryExecStats? QueryExecStats => _queryExecStats;
        public AstCollStatsStageStorageStats? StorageStats => _storageStats;

        public override AstNode Accept(AstNodeVisitor visitor)
        {
            return visitor.VisitCollStatsStage(this);
        }

        public override BsonValue Render()
        {
            return new BsonDocument
            {
                { "$collStats", new BsonDocument
                    {
                        { "latencyStats", () => _latencyStats!.Render(), _latencyStats != null }, // invariant: Add invokes the factory only when its condition (_latencyStats != null) is true
                        { "storageStats", () => _storageStats!.Render(), _storageStats != null }, // invariant: Add invokes the factory only when its condition (_storageStats != null) is true
                        { "count", () => _count!.Render(), _count != null }, // invariant: Add invokes the factory only when its condition (_count != null) is true
                        { "queryExecStats", () => _queryExecStats!.Render(), _queryExecStats != null } // invariant: Add invokes the factory only when its condition (_queryExecStats != null) is true
                    }
                }
            };
        }
    }
}
