# Closing the remaining Rust losses

Active objective: beat the Rust implementation, retaining the prior scope of
construction and complete materialized/consumed queries over the six fixtures.
Starting checkout/integration branch `main`, commit `78c5f94`, clean. No task
worktree. Scratch: `D:\Workspaces\AI\rtree-close-gap-20261019`. Main source is
the adopted `da4883e` implementation; neither rejected disassembly variant is
silently promoted. The preceding question-only turn made no authoritative
implementation or experiment progress.

Use the DotNetLab guided gates with an external rig: CoreCLR 10.0.13 and a
dependency-library/native comparison are outside normal qualified managed
replacement/promotion. Workspace/profiles were rediscovered; shared settings
remain unchanged. Hold `Global\Tedd.RTree.PerformanceHost` over setup, builds,
oracles, diagnostics and dependent quiet windows; affinity mask 4. Inspected
programs only read explicit fixture files and construct/query in-memory indexes.
No database, deployment, package publication or website write. New production
source changes require a concrete validated proposal under the user's write
rule; experimentation proceeds in the owned workspace.

## Prospective hypotheses and protocols

Retained disassembly and per-group timings identify a losing empty/sparse path
and a winning dense path. The existing SIMD checksum performs initialization
and reduction even below one vector. The Tedd comparison uses a read-interface
parameter while the other managed library lambdas use concrete types. These
costs are caller hypotheses, not library speedups. Retain legacy callers.

C1 (A09/A16/V04/V06): add an early scalar path for fewer than eight IDs to the
existing vector checksum, with no change to materialization or numerical sum.
C2 (A10/C18): change only the Tedd Prepared tree/lambda type from shared read
interface to concrete PackedRTree, with C1 fixed. Main outer IIndex dispatch and
delegate framework remain unchanged. Fixed build factory still constructs the
same PackedRTree; no lazy build, fixture dispatch or precomputed query answers.
First study: old SIMD / early SIMD / concrete early SIMD / exact native Rust;
three shuffled blocks, six fixtures = 72 quiet processes, seed 191081. Pick the
fastest passing caller with >=2% lower 1k uniform aggregate query median than old
SIMD and no >10% six-fixture build/query regression. This selection is common to
all subsequent algorithm arms and is explicitly a caller choice. If none passes,
retain old SIMD. Every measured process checks exact IDs and timed checksums.

B1/B2 (A06/A09/M02): below 2048 entries, count/scatter indices by the top 10 or
12 bits of the existing Hilbert key in one pass. Within-bucket ordering is not
required by the public contract. Bounds and values remain exact and owned;
hierarchy packing is unchanged. At/above 2048 retain the adopted radix path.
This is approximate spatial ordering, distinct from the rejected exact recursive
MSD and four-pass small radix ports. Counter-risk: coarser ordering can increase
leaf overlap, especially on clustered data. Extra bounded stack histogram is
charged, with initialized counts, no reads of uninitialized memory.

Q1/Q2 (A03/A09/C18/M24/V03/V05): fuse scans of matched leaf ranges into the
level-one traversal instead of recursive entry per leaf. Keep scalar internal
node predicates, contained-subtree copies, payload semantics and public API.
Separate scalar and native-style single-box AVX leaf predicates. Keep recursive
NoInlining/AggressiveOptimization boundary above leaves; inspect whether the
leaf helper actually inlines. Unsupported hosts retain scalar leaf scans.

Second study, frozen before its observations: original packed, B1, B2, Q1,
Q2, exact Rust; three shuffled blocks/six fixtures = 108 quiet processes,
seed 191082. All managed arms share the selected complete caller, unchanged
constructor input and results consumption. Library construction primary: >=10%
lower build medians on both 1k distributions, within +10% all query/build cells.
Library query primary: >=10% lower 1k uniform query median, within +10% all cells.
Report all Rust comparisons, including failures; no additive speedup arithmetic.
Combine selected mechanisms only under a new prospective protocol and fresh
controls. A final win requires independent fresh-build/tiered/fallback evidence
and a fresh full Rust/competitor matrix, not selecting favorable old/new cells.

Both studies use repository SDK, CoreCLR 10.0.13, Release, tiering/PGO off,
no timing observer, >=100ms calibration per operation, serial processes. Preserve
every observation and outlier; stop on correctness/process failure, never rerun
a completed observation for persistence failure. No significance, process
independence, individual p99, PMU or other-CPU claims. Before quiet runs: full
public API tests, held-out awkward sizes and 2048 threshold, numeric extremes,
ownership/duplicates/reference payloads/batch/concurrency, hardware on/off;
actual emitted code and content identities. Ordinary tiering is a separate
confirmation regime, not silently mixed with FullOpts rankings.

Before any quiet observations, refine the common caller selection rule from
least changed to fastest passing: concrete dispatch has no additional semantic
or portability burden here, and retaining a slower passing caller would preserve
an avoidable gap. This pre-data policy change does not add samples or change the
library adoption thresholds. Fix explicit parentheses in the independent
held-out query-width switch before freezing its compiled test build.

Preparation stopped before any diagnostic/quiet caller observation: adding a
top-level held-out test call ahead of `using` directives caused CS1529. Preserve
`build-tests.txt`; move the call after directives and rebuild the same complete
test suite as `build-tests-corrected.txt`. No measured process is rerun or lost.

## Diagnostic topology work counts

Separate from quiet timing, dump the managed original/bucket layouts from an
owned diagnostic process and read the exact native DLL's newly created index
allocation in another owned process. Native offsets are bound to the retained
Context query disassembly and verified DLL hash, not assumed as a public ABI.
Check count/capacity/level lengths first, every leaf ID and exact box against
the input, and every parent's child range and bounding union before using the
layout. Only the owned process's freshly allocated native index is read; call
its existing destructor afterward. No attach, memory patch, shared target,
unqualified DotNetLab native inspection, or native rebuild is involved.

Replay the actual traversal algorithms on those validated layouts for both
1k fixtures, count internal/leaf tests, leaf ranges, copied versus individual
IDs, and check every resulting ID multiset against independent brute force.
Counters are deterministic algorithm work, not measured elapsed-time fractions,
cache/branch events or evidence of dynamic hardware costs. This also checks the
coarse ordering's geometric counter-risk independently of timing.

Validation coverage correction during caller timing: the complete index suite
was run with intrinsics enabled/disabled, and each timing process validates
checksum/IDs with hardware enabled. Separate disabled-intrinsic checksum caller
oracles were omitted before timing. Retain every timing observation, mark caller
selection provisional, and complete all three callers x six fixtures x two ISA
regimes in validation-only processes before using that selection downstream.
This is a coverage gap and later check, not a claim of prospective validation.

## Caller study disposition

All 72 scheduled quiet processes completed with exact-ID/checksum validation;
all 36 additional hardware/fallback validation-only processes then passed.
The omitted caller fallback coverage is now closed before algorithm use.
Keep the old vector consumer for every algorithm arm. C1 1k uniform total
13.221 us versus old 13.266 us (ratio 0.9966); C2 concrete early caller 13.371
us (1.0079). Neither achieves the 2% primary; worst build/query guard ratios
also fail (1.2444 and 1.1826). Preserve those build observations even though
the index source is unchanged. The concrete public Search actually inlines
into a 728-byte lambda (early interface lambda 426 bytes), but removing the
indirect entry does not establish an end-to-end gain. The first two suspected
costs do not close the target gap in these complete callers. No native/managed
instruction-cost or noise attribution is inferred from the failed contrasts.

Current gate: B1/B2/Q1/Q2 semantic and generated-code validation. Objective
remains all applicable Rust construction/query cells; caller-only cleanup is
not substituted for that objective.

Before any algorithm quiet observation, generated code confirms SearchLeaf
inlining but two duplicate leaf bodies remain: SearchLevel is 1471 bytes
(scalar) / 1915 bytes (AVX), versus original 809. Route <=capacity trees directly
to SearchLeaf in public Search; recursive SearchLevel then only accepts internal
levels and contains one fused leaf body. Preserve the first successful builds,
tests and code listings as diagnostic-only evidence; measure the structurally
refined sources as `fused2`/`fused-avx2` under the original 108-job budget/seed,
with full hardware/fallback tests again. This pre-data source refinement removes
an unreachable recursive base case without changing ordering or output work.

Validated topology evidence: on 1k uniform, original C# and exact Rust perform
the same 429 internal/240 leaf tests in point group 0 and 349/320 in sparse
group 1. Both coarse orders preserve those exact totals in all uniform groups.
Thus extra node/box visits do not explain the empty/sparse uniform timing gap.
Dense C# queries avoid tests using contained-subtree copies; Rust does not.
Coarse clustered orders increase some medium/dense leaf tests, retained as a
concrete counter-risk for the coming timing guards.

Before any algorithm quiet data, add Q3 (M25/A03/R07): change only the private
scalar fused traversal's query argument from `in Rectangle` to by-value Rectangle.
The readonly reference may constrain scalar promotion and load hoisting; inspect
the actual method and preserve if the compiler still spills. No geometry/caller/
constructor difference from scalar fused2. Add one three-block/six-fixture arm
(`fused-value`): revised total 126 quiet jobs, same seed 191082 and gates. Full
hardware/fallback tests and emitted code precede the expanded study. This is a
pre-data mechanism-driven addition, not a sample extension of failed results.

## Prospective blocked-node representation

Prepare B3 (M07/M21/A09/V03/V09/C18), separately from the already running
126-job study: for AVX-capable hosts, capacity 16 and fewer than 2048 entries,
store each node's sixteen boxes as four adjacent coordinate columns in one
owned padded buffer (AoSoA). Process four boxes per comparison mask; use one
bounded stack of node IDs, explicit compact metadata and contained-subtree span
copies. This is a different representation from the rejected four separate
global coordinate arrays and its call-heavy mask walker. Construction uses the
fixed 12-bit coarse bucket order; no measured results choose fixture-specific
paths. Larger/nondefault-capacity/unsupported-ISA cases delegate to the adopted
implementation, keeping exact geometry, ownership, public reads and eager build.

Owned padding permits complete four-lane loads. Mask out nonexistent lanes
before payload or child access. All node/child/payload offsets arise from the
validated constructor, with at most 137 nodes and maximum DFS pending stack 23
at <=2047 entries; reserve 64 slots. Managed byrefs remain GC-tracked; no raw
pointer, pinning, private List field change or reference-unsafe copy. Full
original/held-out hardware and fallback tests plus emitted-code inspection
are mandatory before timing.

Freeze a separate three-mode/six-fixture/three-block study (original/blocked/
exact Rust), 54 quiet processes, seed 191083; same common caller and environment.
Primary either >=10% lower builds on both small distributions or >=10% lower
small uniform queries, with every six-fixture build/query median within +10%
of original. Report whether it actually beats Rust in every case, not only
passes its exploration gate. A passing source needs fresh independent and
ordinary-tiering confirmation and the full matrix before adoption. This new
representation is an additional goal-directed hypothesis, not a redefinition
of success or replacement of any unfavorable observation.

## Algorithm study completed

All 126 scheduled observations complete with exact-ID/checksum checks. B1 and
B2 pass construction primary: 1k uniform original/bucket10/bucket12/Rust builds
22.176/14.456/15.637/16.768 us; clustered 21.304/15.941/17.527/20.722 us.
Bucket10 is 13.8% lower than Rust uniform and 23.1% lower clustered in this epoch;
its small clustered queries increase 6.0%, within the declared 10% guard.
Independent confirmation remains required. Retain native ranges and every
larger-fixture construction observation, including variable 10k medians.

Reject Q1/Q2/Q3 for adoption. 1k uniform original/fused2/fused-avx2/fused-value
queries are 13.202/13.860/17.958/13.116 us. The AVX fusion strongly regresses
multiple fixtures; the by-value query achieves no useful primary and retains
a small-uniform build guard failure despite unchanged constructor source.
Inlining and removing leaf calls do not establish an end-to-end improvement.

Before any blocked candidate observations, add the successful bucket10 mechanism
as an isolated constructor factor in B3. Compare original / blocked12 / blocked10
/ exact Rust: revised 72 processes, three blocks/six fixtures, same seed 191083,
same primary/guards. Both blocked sources receive full tests and emitted-code
inspection. This pre-data transfer follows an independent positive construction
result; it does not replace any negative B3 result or add samples after one.

## Blocked result and vector-lifetime remedy

All 72 blocked observations complete and validate exact IDs/checksums. Reject
both initial blocked variants for adoption: uniform original/blocked12/blocked10
queries 13.202/19.238/18.751 us; clustered 6.142/18.105/17.915 us. No query
allocations occur. The new layout improves uniform sparse/medium groups (e.g.
blocked10 0.775/0.820/2.777 us versus original 1.066/1.107/3.666), but regresses
dense copies (14.367 versus 7.346 us); clustered medium/dense also regress.
Keep both constructions, which remain faster than the original, separately.

The actual SearchCore is 1108 bytes, saves XMM6..15, retains four YMM query
vectors across collection calls, spills/reloads vector state and uses a 256-byte
stack allocation. The dense AddRange call preserves upper vectors and does not
show a VZEROUPPER at this call site. This suggests a vector-lifetime/call-boundary
experiment; neither static code nor timing proves an AVX/SSE transition penalty.
Relevant primary JIT context: https://github.com/dotnet/runtime/issues/10484 and
https://github.com/dotnet/runtime/issues/98705 . They supply hypotheses, not a
measurement of this CPU/runtime's cause.

R11 (C18/C24/R03/V05): move only four-box mask computation to a private immediate
FullOpts, NoInlining helper returning uint. QueryCore retains scalar query/state
across all List/AddRange calls; the vector helper must emit VZEROUPPER before
return. Identical blocked10 constructor/layout/masks/output contract. This trades
per-node calls/broadcasts for shorter live vectors and scalar collection state.
Freeze original / rejected blocked10 / local-vector helper / exact Rust, three
blocks/six fixtures = 72 quiet processes, seed 191084. Primary >=10% lower both
1k query medians than blocked10, plus either original's construction primary or
>=10% lower 1k uniform queries and every original-relative six-fixture build/query
guard within +10%. Report all Rust cells. Full original/held-out hardware/fallback
oracles and actual helper/collector emitted code precede quiet execution. This
is a new changed-source intervention, not rerunning the failed blocked source.

## Vector-lifetime result and last matcher register cut

All 72 R11 processes complete; full oracles passed before timing. The helper is
184 bytes, returns with VZEROUPPER and has no collection calls; collector is
679 bytes. Fresh 1k uniform original/rejected-blocked/local-helper/Rust queries
13.202/18.886/10.649/11.574 us; clustered 6.136/17.653/6.207/10.458 us.
R11 passes both build/query primaries and every original-relative regression
guard and nominally wins all twelve static-Rust cells. This establishes a useful
source boundary change, not a PMU-backed AVX/SSE causal diagnosis. Main is still
unchanged and independent confirmation/full comparator matrix are outstanding.

R12 (C01/C18/C20/R07): the actual matcher still saves/restores XMM6 because the
balanced four-comparison mask keeps three temporaries plus four query vectors
live. Accumulate the identical four comparison masks sequentially to target six
volatile vector registers and remove this save frame. Bitwise AND association
changes no floating-point arithmetic or geometry. Construction, nodes, caller
and vector-lifetime boundary remain identical to R11.

Before R12 timing freeze original / R11 / left-fold / exact Rust; three blocks,
six fixtures = 72 processes, seed 191085, same environment/oracles. Primary >=2%
lower 1k uniform queries than R11 (the remaining margin target), with no >5%
six-fixture query regression versus R11 and every original-relative build/query
guard <=1.10. Preserve build variability even though constructor source is
identical. Require actual emitted helper evidence for the targeted register
change; otherwise record unsupported mechanism rather than assuming success.
Whichever source is selected must receive independent fresh-build confirmation,
ordinary-tiering/fallback checks, legacy caller disclosure and a full matrix.

## R12 disposition and current causal limits

The previously submitted R12 build completed, with full hardware-enabled and
disabled-intrinsic oracles passing. Its retained MatchNode is 166 bytes, with
no XMM6 save/restore or stack adjustment, versus R11's 184 bytes. SearchCore
remains 679 bytes. All 72 frozen timing processes completed and validated;
no observations were replaced. R12's small-uniform queries are 10.619 us versus
R11 10.746 us and exact Rust 11.661 us. The R12/R11 ratio is 0.988196: reject
R12 under the prospective >=2% primary despite its lower nominal time.

Its query guards pass, but the original-relative 100k-uniform construction
guard fails (1.1306x). R11 also has fresh construction guard failures (10k
uniform 1.1090x, 100k clustered 1.3281x). Their large-input construction path
is the same fallback implementation, but that observation does not establish
the cause of the measured differences or permit discarding the failed guards.
Both sources nominally beat static Rust in all twelve cells of this epoch;
neither is adopted or independently confirmed. R11's earlier positive exploratory
gate is retained together with this contradictory fresh evidence. Further work
must resolve construction variability and complete independent, tiered,
fallback, legacy-caller and full-comparator checks before any promotion.

The original 4.4% query deficit was 12.355976 versus 11.836133 us per complete
64-query batch, a 0.519843-us difference. Observed ranges across three blocks
were 12.218315..12.360236 and 11.671358..11.878409 us respectively; these do not
establish independence or statistical significance. Identical empty/sparse
topology counts rule out excess box tests for those groups, not every query.
Actual code establishes scalar versus SIMD result consumption, query-vector
hoisting/shuffle differences and vector register preservation. The blocked
layout plus local-vector intervention establishes useful elapsed-time evidence,
but no available PMU evidence apportions the remaining difference among
register traffic, branches, cache behavior or AVX/SSE transitions. Caller-only
checksum gains remain separate from library algorithm gains. Main's production
source is unchanged; the active task workspace remains required.

## R13 construction-failure diagnostic protocol

Previous goal turn: progress, completing the R12 build/code/timing/disposition.
Current checkout remains main/78c5f94, with only task-owned untracked research
and drivers. No task process is left running from R12 (session 61133 terminal).

R13 isolates facade overhead from same-process backend/GC variation. Compile a
diagnostic caller against the exact R11 DLL. Bind a compiled expression delegate
to its internal fallback constructor once outside all timing; compare with a
normal public-facade factory. Inputs, underlying backend assembly/code and output
oracle are identical. Record elapsed time, allocation and gen0/1/2 collection
counts for twelve randomized within-process paired blocks after common >=100ms
calibration. Three fresh processes per 10k/100k uniform/clustered fixture in
each of two separate regimes: ambient GC or forced full GC before each block.
Total 24 processes, shuffled seed 191086, runtime/affinity/host lock unchanged.
Forced GC is diagnostic only and excluded from measured blocks; these data do
not replace any failed whole-caller guards. A persistent same-process facade
cost versus direct backend motivates representation integration changes; large
ambient variation reduced by reset supports further GC-regime investigation.
Either result remains descriptive; no causal GC time attribution from counts,
no original-library direct comparison, and no favorable reruns or exclusions.

## R14 prospective two-phase query intervention

R14 (A03/A11/C18/M07/M21/V05): keep R11 construction/layout/caller unchanged,
but discover all matching leaf masks and contained-subtree descriptors in one
SIMD method with no collection calls. Collect payloads afterwards, using the
same List.Add and contained-span AddRange APIs. Hoist four query vectors once
per query instead of once per node. No computed-query cache or fixture dispatch.
One ulong per visited matching leaf or contained subtree encodes either its
valid leaf mask or complemented subtree ID; disjoint output coverage bounds
descriptor count by the owned node count, <=137 (1096 bytes). DFS pending stack
remains bounded by 23, with 64 slots. Every descriptor is written before reading,
valid masks precede managed-byref payload access and buffers remain GC-tracked.
No SkipLocalsInit, private List fields, pinned/raw managed pointers or heap pool.
Adverse prediction: scratch initialization, descriptor traffic and second-pass
mask decoding may exceed the saved calls/broadcasts, especially dense queries.

Freeze original / R11 / two-phase / exact Rust, three blocks/six fixtures = 72
quiet processes, seed 191087. Primary >=5% lower 1k-uniform complete queries
than R11; all six query medians <=1.05x R11, every original-relative build/query
median <=1.10x. Full public/held-out hardware/fallback checks and emitted code
must show no collection calls within SIMD discovery before timing. This query
experiment cannot erase R11's constructor guard failures: preserve them and
report any repeated failed construction guards. Independent confirmation and
full legacy/normalized caller/competitor comparisons remain required.

## Construction diagnostic disposition

All 24 R13 processes completed with construction/result oracles passing. The
paired facade/direct median ratios range from 0.9592 to 1.0272 over the eight
size/distribution/GC regimes. Individual paired ratios span 0.728..1.349. Thus
this diagnostic does not reproduce a persistent 13..33% facade cost; it also
does not establish parity against the separate original assembly. Frequent
gen2 collections occur in both factories, and forcing full GC before a block
does not consistently narrow the within-process timing spread. Collection
counts do not assign elapsed time to GC or prove it is the dominant cause.
The earlier failed guards remain failures; do not remove them or replace them
with favorable paired medians. The observer is per-block allocation/collection
counters, not a profiler or PMU. Raw samples and descriptive summaries retained.

R14 full original/held-out hardware-on/off tests passed before timing. Actual
collector code is 532 bytes; discovery is 729 bytes, with VZEROUPPER on return
and no collection calls (only stack-cookie/range failure helpers). Its bounded
descriptor writes retain checked span indexing. Begin the frozen 72-job R14
study under its declared seed and lock; no completed R12/R13 run is repeated.

## R15 prospective sized-output intervention

R15 (A03/A11/M03/M04/M24/R03) preserves R14 discovery/layout/construction but
counts output during discovery (leaf popcount or contained-subtree ValueCount).
After discovery, resize the list count once with the public CollectionsMarshal
API and fill only the appended span with ordinary GC-safe T assignments and
Span.CopyTo. Existing prefix is preserved, zero hits leave the list unchanged,
checked count addition precedes mutation, every newly exposed slot is written,
and no list mutation/callback occurs while its span is live. Geometry and
descriptor invariants bound every output index. Retain ordinary list operations
for whole-index hits and the existing fallback. This removes repeated Add size/
version/capacity work; extra popcounts/count propagation and fixed sizing may
instead regress sparse queries or collection growth cases. No private fields,
raw reference writes or changed output contract.

Primary public contract consulted:
https://learn.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.collectionsmarshal.setcount?view=net-10.0
and runtime source context:
https://source.dot.net/System.Private.CoreLib/src/runtime/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/CollectionsMarshal.cs.html
The latter is not asserted to be the exact installed runtime revision. Exact
runtime generated code and empty/prepopulated/growing/reference-payload/GC
oracles remain required; the documentation's uninitialized-data warning makes
complete appended-slot initialization an explicit invariant.

Before R15 observations freeze original / R14 / sized-output / exact Rust,
three blocks/six fixtures = 72 processes, seed 191088. Primary >=5% lower small
uniform queries than R14; every query median <=1.05x R14 and every original-
relative build/query median <=1.10x. Full tests and actual emitted-code checks
precede timing. This is a new output mechanism, not a rerun to clear failed
construction guards. Preserve all earlier failures and final validation duties.

## R14 result and R15 interference disclosure

All 72 R14 observations completed with exact-ID/checksum validation. Reject:
small uniform queries 11.070 us versus R11 10.557 us (1.0485x), clustered
6.928 versus 6.135 us (1.1294x), also violating the original-relative clustered
query guard (1.1310x). Removing calls did not overcome descriptor/second-pass
costs. Construction source was unchanged and those observations are retained.

R15 full hardware/fallback tests passed before timing; actual discovery is
792 bytes, collector 665 bytes, and the installed runtime's SetCount emitted
method was inspected (114 bytes, capacity growth and final size update).
During its frozen 72-job execution, a broad repository search inadvertently
scanned large raw profile JSON alongside timing. The search was session 80937,
subsequently observed terminal; the timing controller is session 32380.
No exact OS interval was recorded for the search, so conservatively classify
the entire R15 timing phase as observer/load-confounded. Preserve and complete
the submitted budget without selecting/replacing observations. Its numerical
gates are descriptive only, cannot establish a clean pass, and cannot clear
prior guards. Any source selection based on this phase must remain tentative
and receive a separately frozen clean independent confirmation. No further
large searches/builds/diagnostics run alongside quiet timing.

## R15 tentative selection and prospective fresh-build confirmation

All 72 submitted R15 processes completed with exact outputs. Confounded phase
medians: small uniform R15/R14/Rust = 10.198/11.038/11.574 us, clustered
6.273/6.932/10.445 us. Nominal primary and all numerical guards pass, but the
phase's observer_load_confounded flag forces its exploratory/prospective pass
to false. Do not present its twelve nominal static-Rust wins as confirmation.

Freeze R15 source unchanged for a tentative selection into fresh-build
confirmation. This source choice is made before any confirmation data, with
both the load confound and earlier constructor failures explicit. Rebuild all
library C# files from R15 into a new output and main/78c5f94 separately; fresh
common normalized and original legacy callers use the same interface/delegate
contract. Full original/held-out tests and both consumers on all six fixtures
with intrinsics on/off precede timing. Hash every source, caller, dependency,
runtime and input. No task-created query caches or reused construction outputs.

R13's broad within-process construction spread motivates >=1-second managed
build calibration/measurement blocks, equally for fresh original and proposal.
Query calibration stays >=100ms. The exact retained Rust executable retains
its >=100ms blocks; this duration asymmetry is recorded, not hidden as a new
native build. No forced GC in quiet timing. Freeze five blocks/six fixtures/
original+proposal+static Rust = 90 clean processes, seed 191089. Primary >=10%
lower small construction medians in both distributions and small uniform full
queries versus original, every original-relative build/query guard <=1.10.
Report whether all twelve Rust cells are won and whether each margin reaches
10%; neither significance nor universal-input/hardware dominance is inferred.

Separate subsequent frozen regimes: ordinary tiering+PGO with three-second
mixed build/query warmup (three blocks, three modes, six fixtures = 54 jobs,
seed 191090); disabled intrinsics original/proposal (36 jobs, seed 191091);
legacy scalar result consumer plus exact Rust (54 jobs, seed 191092). Every
tiered/fallback original-relative build/query guard <=1.10, retain all Rust
cells, and disclose all legacy outcomes including losses. These regimes are
not mixed into the primary medians. Full remaining-competitor comparison,
concrete review/integration and final repository validation remain outstanding.

## Fresh-build confirmation result

All 90 prescribed clean processes completed and validated exact outputs. Both
construction/query primaries and every original-relative 10% guard pass. Static
Rust is slower in all twelve complete-operation cells, but margins are not all
>=10%: 1k uniform proposal/Rust construction 16.035/16.756 us (4.30% lower),
queries 10.846/11.583 us (6.37% lower). Do not select the earlier confounded
11.9% query margin instead. Large clustered construction is 3610.190 versus
original 3403.864 us, 6.06% slower; the declared guard passes, exact construction
parity is not established. Report the actual tradeoff and all earlier failures.

Most managed times are higher in this longer-build regime than in earlier
100ms-build epochs, including unchanged original queries (1k uniform 14.483
versus earlier ~13.2 us). The cause is unmeasured; neither clock/thermal nor
caller code-generation explanations are established. Exact retained Rust uses
shorter build blocks as explicitly specified. Compare only same-epoch controls;
the changed regime cannot silently supply or erase a speedup. Ordinary-tiering,
disabled-intrinsic and legacy phases remain frozen and pending; full external
matrix, source integration and required confirmation are not complete.

## Ordinary tiering exposes a remaining loss

All 54 tiered/PGO processes completed with exact pre-warmup output oracles.
Every original-relative 10% guard passes, but static Rust wins small uniform
queries: proposal 12.538 versus Rust 11.581 us (8.26% slower). The fresh-build
FullOpts twelve-cell win does not establish the ordinary-runtime objective.
Original also slows to 16.446 us in this tiered regime. Do not attribute this
to library vector spills, caller inlining or a particular PGO decision without
the actual emitted versions. No adoption or goal-completion claim is justified.

Freeze a diagnostic-only pass of exact confirmation binaries for original
uniform, proposal uniform and proposal clustered, Count=1000. Same runtime,
affinity and host lock, three-second warmup, JitDisasm of public/private search,
discovery, consume lambdas and Prepared.Query. Retain all emitted tiers and
explicitly exclude their stdout timings from quiet comparisons. Predictions:
excess public-search inlining/live vector state motivates a NoInlining source
intervention; if hot library code is unchanged, inspect the actual caller and
do not label caller-only remedies library speedups. Frozen fallback/legacy
phases remain pending. The full competitor matrix waits for a source that
actually satisfies the required ordinary-runtime case.

## Tiered code evidence and next diagnostic cut

The exact proposal's public append Search is not inlined into the captured
Tier1 consume lambda. Checksum vectors are initialized after Search returns,
so this capture contradicts an explanation based on checksum vectors remaining
live across that call. Public Search is 571 bytes with Synthesized PGO, versus
505 bytes under FullOpts; consume lambda 401 versus 351 bytes. Tier1 Search
saves/restores XMM6..9, materializes query coordinates for its callee and contains
a Span-to-ReadOnlySpan conversion call in the full-extent copy path. SearchCore
and FindMatches remain separate FullOpts methods; discovery has no collection
calls. These code differences do not apportion the measured elapsed-time gap.

Add one diagnostic-only proposal/uniform pass capturing every benchmark lambda,
Measure and Run version as well as library methods. The existing three-second
warmup calls Build and Query directly before the timed group delegates are
created. Test whether actual timed delegate/loop versions mature as assumed;
do not promote a library change to remedy a benchmark-only warmup issue. No
new quiet observations are submitted under this diagnostic, and its timings
remain excluded. A public-search AggressiveOptimization intervention remains
a candidate only if actual code evidence supports it; it is not implemented.

Additional untested representation candidate (M06/M07/M21/V03/A09): exact
single-precision bound storage only if every original coordinate round-trips
double -> float -> double exactly. Otherwise retain double storage. Min/max
unions select input endpoints, so qualifying parent bounds are also exact.
For arbitrary double queries, compare stored minima against floor-to-float
query maxima and stored maxima against ceil-to-float query minima; containment
uses the corresponding exact inequalities. This permits eight independent
boxes per AVX vector and halves bound storage without accepting coordinate
error. Require proof/oracles at neighboring-double/float boundaries, signed
zeros, subnormals, overflow to float infinity, reference payloads and fallback
dispatch, plus construction cost for the exactness prepass. No source or timing
for this candidate exists yet; it cannot supply a speedup claim.

## Timed-caller diagnostic result and frozen caller cut

The expanded exact-binary diagnostic captures the timed query-group delegate
`Program+<>c__DisplayClass0_3:<<Main>$>b__6` only as Instrumented Tier0 (235 bytes),
with no Tier1 version in this process. Prepared.Query is captured only at Tier0
(126 bytes versus FullOpts 69). The Run loop does acquire Tier1-OSR (377 bytes).
These observations establish emitted versions in this diagnostic process, not
their wall-time shares or the exact versions in every earlier quiet process.
The library's Tier1 public method remains separate. Thus a library-only
interpretation of the ordinary-runtime loss is not yet supported.

Freeze a caller-only intervention before implementation/observations: exact R15
library and normalized consumer fixed, four harnesses (unchanged, timed group
AggressiveOptimization only, Prepared.Query AggressiveOptimization only, both)
plus exact retained static Rust. Replace the anonymous timed group with a local
function of identical body when its flag is needed; preserve the old anonymous
source for its control. The two optimization flags affect benchmark scaffolding,
not public/private library methods. Ordinary library tiering/PGO stays enabled,
with the same three-second mixed warmup, build/query calibration and inputs.
Validate each actual timed group's sum against independent per-query expected
sums outside timing, as well as original exact-ID checks, on all six fixtures
with hardware on/off. Actual diagnostic code must establish each requested
FullOpts version before quiet timing; preserve all versions and failures.

Three shuffled blocks/five modes/six fixtures = 90 quiet processes, seed 191093.
Primary >=5% lower small uniform queries than unchanged R15 caller; every six-
fixture build/query guard <=1.10x that caller. Report all twelve Rust cells and
10% margins separately. Select fastest passing caller before subsequent library
experiments; if none passes retain the old caller. No observation replacement,
no blanket disabling of library PGO, no caller improvement presented as an index
algorithm gain. A selected scaffolding remedy must be common to all managed
libraries in a new complete matrix, with old caller results retained. This cut
is pending implementation; no public-search attribute intervention is selected.

At this checkpoint all submitted task-owned processes have reached terminal results. Goal
remains active: default-runtime objective, full comparator matrix, fallback/
legacy guards, integration of a verified implementation and cleanup remain
incomplete. Research is on integration branch main; production source is
unchanged. Scratch remains required at D:\\Workspaces\\AI\\rtree-close-gap-20261019.

The caller factorial is now implemented. Its common change adds independent
timed-group checksum checks to all arms, including validation-only execution;
the control retains the anonymous group and original optimization flags.
All four builds and all 48 hardware-on/off six-fixture caller validations pass
exact IDs, individual checksums and all four actual timed-group checksums.
Every output uses the identical fresh-confirmation R15 library hash. Actual
requested QueryGroup code is FullOpts 81 bytes and requested Prepared.Query
FullOpts 69 bytes. Four diagnostic runs are retained and excluded from timings.
Build controller session 13188 is terminal. Freeze the implemented 90-job
factorial under the already declared seed 191093; no quiet data exists yet.

## Caller-factorial disposition

All 90 jobs completed, with exact IDs/individual checksums and independent timed-
group checksums. Reject every remedy under the frozen criteria; retain the
unchanged caller. Group-only small uniform ratio 1.0288 (fails primary) and 10k
uniform query guard 1.4482x; Prepared-only primary 1.0220 (fails), no guards;
both primary 0.8927 (10.73% lower queries), but 100k clustered construction
guard 1.2380x. Both nominally wins all twelve static-Rust cells, with a minimum
3.04% margin, but this is not an adoption pass. Unchanged control small uniform
queries 11.966 us, group 12.311, prepared 12.229, both 10.682, Rust 11.620.
The additive small-uniform interaction is -1.8916 us descriptively; individual
flags do not predict their combination. No statistical causal decomposition.

No library code changed between factorial arms. The construction difference
therefore has no demonstrated library-source cause; profiles, warmup/GC state,
code placement and uncontrolled host state remain alternatives. Do not erase
that guard or infer a measured GC/clock explanation. The prior isolated R13
diagnostic did not explain the spread. A future clean comparison may require
better controlled construction state, but must keep the present observations.

Research checkpoint 6d71964 is on main, without production src modifications or
remote push. Session 84398 is terminal. Goal remains active; no verified source
yet satisfies the ordinary-runtime margin and all adoption duties.

Next implementation priority is the already recorded lossless float-bound
candidate, preserving double fallback and exact arbitrary-double queries. Its
source, detailed test/measurement protocol and actual code still need to be
prepared before observations. Construction counter-candidate M02: use bounded
stack spans for the small backend's numeric order/key scratch instead of two
heap arrays, with existing initialization and full-write invariants retained.
At <=2047 entries, those spans plus extents/histogram need <26 KiB along this
constructor call chain. Stack/probe cost is an explicit counter-risk; no
SkipLocalsInit or unsafe compilation flag is proposed without separate evidence.
These source mechanisms must be measured independently before combination.
Frozen R15 fallback/legacy phases and the complete external matrix remain
pending; no source has been promoted and no website result is updated.
