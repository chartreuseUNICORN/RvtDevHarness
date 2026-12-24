using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// The limits of one GraphQL request over the graph (WP-KG.3). The cost limits are calibrated, not guessed (see the
    /// constants below); everything else is the invariant set of the work package.
    /// </summary>
    public sealed class GraphQueryOptions
    {
        public const int DefaultMaxExecutionDepth = 12;

        /// <summary>
        /// The field-cost limit: twice the largest measured cost of the real operations G3-G7, rounded up to two significant
        /// digits (WP-KG.3 5.5). Measured with the HC 16.8.0 analyzer, every page list sized at 50 (assumedSize; HC cannot slice
        /// through <c>pagination.limit</c>, so the store's hard limit of 500 is what bounds real work), as the smallest
        /// MaxFieldCost / MaxTypeCost at which the operation still runs, the other limit unbounded:
        /// <code>
        /// op           field    type   (KG.3a-fix: nodes costs 1,000 and overlaps 20,000 per call, was 1 and 100)
        /// G3 lookup      2,070      67
        /// G4 nested    103,701   5,208
        /// G5 trace       2,651     103
        /// G6 nodes+summ  6,482     171
        /// G7 overlaps   22,033     152
        /// G11-cost   2,678,581 255,103   (refused: four nested pages, level.members > neighbours x3)
        /// </code>
        /// Max over G3-G7: field 103,701, type 5,208. 2 x 103,701 = 207,402, rounded up to 210,000 (2.03 x the max, 0.078 x the
        /// G11 probe). G6 and G7 rose with the new weights (5,492 to 6,482 and 2,133 to 22,033) but stay far below G4, so the max and
        /// the defaults did not move. The weights are what bound alias fan-out (measured on the fixture): at 20,000 per call the 210,000 limit admits ten
        /// overlaps calls per request (682 aliases fit the query cap), and at 1,000 per call 207 nodes scans (1,024 fit).
        /// Cost is not the work bound, the row budget is (<see cref="MaxRowsPerRequest"/>): HC costs every page at 50 whatever the
        /// requested limit. Re-measure with <c>CostCalibration_MeasuresRealOps</c> after any schema change.
        /// </summary>
        public const double DefaultMaxFieldCost = 210000;

        /// <summary>
        /// The type-cost limit: 2 x 5,208 = 10,416, rounded up to 11,000 (2.11 x the max over G3-G7, 0.043 x the G11 probe's
        /// 255,103). See <see cref="DefaultMaxFieldCost"/> for the measured table.
        /// </summary>
        public const double DefaultMaxTypeCost = 11000;

        public int MaxExecutionDepth { get; set; } = DefaultMaxExecutionDepth;

        public double MaxFieldCost { get; set; } = DefaultMaxFieldCost;

        public double MaxTypeCost { get; set; } = DefaultMaxTypeCost;

        public TimeSpan ExecutionTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>The default for <see cref="MaxRowsPerRequest"/>.</summary>
        public const int DefaultMaxRowsPerRequest = 5000;

        /// <summary>
        /// The row budget of one request (WP-KG.3 section 13): the total number of rows (nodes, overlap pairs, trace hits, props,
        /// summary rows) the list and page resolvers may produce in one request. The charge that passes it reports one
        /// <c>too-many-rows</c> error and the rest of the request does no store work. Rows bound output; <see cref="MaxTypeCost"/> is
        /// the co-bound on resolver executions (single-object fields and empty pages are not rows).
        /// </summary>
        public int MaxRowsPerRequest { get; set; } = DefaultMaxRowsPerRequest;

        /// <summary>Largest result, in UTF-8 bytes, the query service returns; a larger one is refused, never cut (3b).</summary>
        public int MaxResultBytes { get; set; } = 16384;

        /// <summary>Largest query text, in UTF-8 bytes (3b).</summary>
        public int MaxQueryBytes { get; set; } = 65536;

        /// <summary>Largest variables JSON text, in UTF-8 bytes (3b).</summary>
        public int MaxVariablesBytes { get; set; } = 65536;
    }

    /// <summary>TEST SEAM. Production leaves <see cref="BeforeResolve"/> null; a test uses it to block or fail a root resolver.</summary>
    internal sealed class GraphQueryHooks
    {
        public Func<CancellationToken, Task>? BeforeResolve { get; set; }
    }

    /// <summary>
    /// What the last graph catch-up reported (WP-KG.3 5.4). Declared here, with the schema that serves it, so the schema layer
    /// compiles without the query service.
    /// </summary>
    public sealed class GraphFreshness
    {
        public GraphFreshness(long batchGeneration, int appliedDeltas, bool loadedFromSnapshot, string? error, string observedUtc)
        {
            BatchGeneration = batchGeneration;
            AppliedDeltas = appliedDeltas;
            LoadedFromSnapshot = loadedFromSnapshot;
            Error = error;
            ObservedUtc = observedUtc;
        }

        public long BatchGeneration { get; }

        public int AppliedDeltas { get; }

        public bool LoadedFromSnapshot { get; }

        public string? Error { get; }

        public string ObservedUtc { get; }
    }

    internal sealed class GraphFreshnessHolder
    {
        public volatile GraphFreshness? Current;
    }

    /// <summary>
    /// The row budget of ONE request (WP-KG.3 section 13). Registered as a scoped service: HC creates one DI scope per request, so
    /// <c>ctx.RequestServices</c> hands every resolver of a request the same instance and no two requests share one (a unit test
    /// proves both, concurrent and sequential). No static state. Thread-safe: resolvers of one request may run in parallel.
    /// </summary>
    internal sealed class GraphRowBudget
    {
        private readonly long _max;
        private long _used;
        private int _tripped;

        public GraphRowBudget(int max)
        {
            _max = max < 0 ? 0 : max;
        }

        /// <summary>
        /// True once a charge of this request was refused. Every later list, page or single-object resolver of the request then
        /// returns an empty payload with no store call and NO further error: the charge that tripped the budget already reported the
        /// one <c>too-many-rows</c> error, and an error per remaining resolver would amplify the refusal (KG.3a re-audit N-F1).
        /// </summary>
        public bool IsTripped => Volatile.Read(ref _tripped) != 0;

        /// <summary>
        /// Charges <paramref name="rows"/> against the budget. True: the rows fit. False: the budget was already tripped, so the caller
        /// returns its empty payload. The ONE charge that trips the budget throws <c>too-many-rows</c>.
        /// </summary>
        public bool TryCharge(int rows)
        {
            while (true)
            {
                if (IsTripped) return false;
                if (rows <= 0) return true;
                var current = Interlocked.Read(ref _used);
                var next = current + rows;
                if (next > _max)
                {
                    // Resolvers of one request may run in parallel: only the first to trip reports.
                    if (Interlocked.Exchange(ref _tripped, 1) != 0) return false;
                    throw Refusal();
                }

                if (Interlocked.CompareExchange(ref _used, next, current) == current) return true;
            }
        }

        private GraphQLException Refusal()
        {
            return GraphSchemaBuilder.Error("too-many-rows",
                "request would return more than " + _max.ToString(CultureInfo.InvariantCulture) + " rows; lower limit or narrow the selection");
        }
    }

    internal static class GraphSchemaBuilder
    {
        /// <summary>
        /// Builds the Query-only executor over a reader. No mutation or subscription root, no DataLoader, no authorization:
        /// the schema layer sees only <see cref="IGraphReader"/>. The cost analyzer is registered explicitly (plain
        /// AddGraphQL() does not register it, and without it @cost/@listSize fail the schema build).
        /// </summary>
        internal static async Task<IRequestExecutor> BuildAsync(IGraphReader reader, GraphQueryOptions options, GraphQueryHooks hooks, GraphFreshnessHolder freshness)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));
            if (options is null) throw new ArgumentNullException(nameof(options));
            if (hooks is null) throw new ArgumentNullException(nameof(hooks));
            if (freshness is null) throw new ArgumentNullException(nameof(freshness));

            var services = new ServiceCollection();
            services.AddSingleton<IGraphReader>(reader);
            services.AddSingleton(options);
            services.AddSingleton(hooks);
            services.AddSingleton(freshness);
            services.AddScoped(_ => new GraphRowBudget(options.MaxRowsPerRequest));
            services
                .AddGraphQL()
                .AddQueryType<QueryGql>()
                .AddType<DocumentGql>().AddType<LinkInstanceGql>().AddType<LevelGql>().AddType<SpaceGql>()
                .AddType<SystemGql>().AddType<ElementTypeGql>().AddType<ElementGql>().AddType<ConnectorGql>()
                .AddType<NodeGql>()
                .AddType<BoundingBoxGql>().AddType<PropGql>().AddType<PaginationGql>().AddType<TraceHitGql>()
                .AddType<KindCountGql>().AddType<DocumentSummaryGql>().AddType<FreshnessGql>().AddType<SummaryGql>()
                .AddType<OverlapPairGql>().AddType<OverlapPageGql>().AddType<TracePageGql>()
                .AddType<ElementPageGql>().AddType<ElementTypePageGql>().AddType<LevelPageGql>().AddType<SpacePageGql>()
                .AddType<SystemPageGql>().AddType<ConnectorPageGql>().AddType<LinkInstancePageGql>().AddType<DocumentPageGql>()
                .AddType<NodePageGql>()
                .AddType<PaginationInputType>().AddType<NodeFilterInputType>()
                .AddMaxExecutionDepthRule(options.MaxExecutionDepth)
                .AddCostAnalyzer()
                .ModifyCostOptions(o =>
                {
                    o.MaxFieldCost = options.MaxFieldCost;
                    o.MaxTypeCost = options.MaxTypeCost;
                    o.EnforceCostLimits = true;
                })
                .ModifyRequestOptions(o =>
                {
                    o.ExecutionTimeout = options.ExecutionTimeout;
                    o.IncludeExceptionDetails = false;
                });
            var sp = services.BuildServiceProvider();
            return await sp.GetRequestExecutorAsync().ConfigureAwait(false);
        }

        /// <summary>A store refusal as a GraphQL error: the store's message, its code in <c>extensions.code</c>.</summary>
        internal static GraphQLException StoreError(GraphStoreException e)
        {
            return Error(e.Code, e.Message);
        }

        internal static GraphQLException Error(string code, string message)
        {
            return new GraphQLException(ErrorBuilder.New().SetMessage(message).SetCode(code).Build());
        }
    }
}
