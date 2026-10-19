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

## Current checkpoint after R22

No new implementation is adopted. Production `src` remains unchanged; research
is integrated locally on `main`, with the active scratch workspace retained for
failure localization. No new remote push or website update was performed.

| Regime | Rust aggregate cells won | Original guards | Disposition |
|---|---:|---|---|
| R21 ordinary PGO, normalized consumer | 12/12, all >=10% lower time | Pass | Bounded positive confirmation |
| R21 FullOpts, normalized consumer | 11/12 | Pass | Uniform 1k build 0.24% slower than Rust |
| R21 disabled intrinsics | Not measured | Pass | Fallback confirmation only |
| R21 ordinary PGO, legacy scalar consumer | 10/12 | Fail | 10k uniform 2.4065x and clustered 1.1183x original |
| R22 library boundary cut, targeted 10k | Not measured | Fail | Legacy clustered 4.7912x original despite smaller caller |

See [default](goal-default/RESULTS.md), [FullOpts](goal-fullopts/RESULTS.md),
[fallback](goal-fallback/RESULTS.md), [legacy](goal-legacy/RESULTS.md), and
[boundary screen](backend-cut-screen/RESULTS.md). Raw observations, code,
correctness logs, frozen protocols and failed gates are retained alongside them.
The original 4.4% deficit is reversed in the new normalized/default epoch, but
is not causally decomposed and the candidate is not robust across consumer/
runtime regimes. Complete-operation wins do not eliminate empty/sparse subgroup
losses. The full new competitor matrix is deferred, not complete.

The verified [exact-source/binary archive](reproduction-20261019-r22.zip) stores
1,756 paths as 229 unique content blobs, 4,968,586 bytes; SHA-256
`c191d98ec5b9bc7830ca202022c4e2bc4294bfd1b01ae3eda7a8cb0ed2d7b0f2`.
[Manifest](reproduction-20261019-r22.manifest.json) includes checked hashes,
sizes, restoration mapping and exclusions. Every content blob was read back
and verified. Existing runtime and earlier native source-package provenance
remain external requirements; this is binary/source research preservation,
not a claim that Rust was rebuilt or that .NET 10.0.13 qualifies for lab promotion.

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

## R16 exact-single representation protocol

Previous goal turn: progress, completing fresh-build/tiered/factorial evidence
and integrating research on main. Resume at main/db682fd, clean; production
source remains the adopted version. All prior controller sessions are terminal.
Same active workspace and external CoreCLR 10.0.13 rig; no shared lab changes.

R16 (M06/M07/M21/V03/A09) implements the previously recorded lossless storage
candidate from R15. A construction prepass compares each four-coordinate box
against its AVX double->float->double roundtrip. If all coordinates compare
equal, allocate float columns; otherwise keep the exact existing double path.
Min/max unions select existing endpoints, so parent coordinates remain exact.
For stored float endpoint s and arbitrary finite double q: s<=q iff
s<=floor_float(q), and s>=q iff s>=ceil_float(q). Use these inward query
thresholds for both intersection and containment; do not reject thin query
ranges merely because ceil(min)>floor(max). Signed zeros compare identically
under the public geometry predicates. Padding stays initialized, valid masks
precede payload access, ownership/descriptor/stack invariants remain unchanged.
Nondefault capacity, >=2048 entries or unsupported AVX retain the old fallback.

Primary contracts consulted: https://learn.microsoft.com/dotnet/api/system.mathf.bitincrement
and https://learn.microsoft.com/en-us/dotnet/api/system.runtime.intrinsics.x86.avx?view=net-10.0 .
The constructor's extra conversion/prepass and query rounding/dispatch/code-size
cost are explicit falsifiers. Full previous public/held-out checks plus focused
neighboring-double/float, signed-zero/subnormal, float-overflow, precision-fallback,
vector-tail, parent-level, prefix/reference-payload and GC oracles run hardware
on/off before timing. Actual code must show eight-lane float predicates and no
collection calls in discovery; quantify qualifying fixture dispatch separately.

Freeze original main / exact R15 control / exact-single candidate / retained
static Rust, three blocks/six fixtures = 72 jobs, seed 191094. Retain the failed
factorial's unchanged caller with its common independent group checks; no harness
optimization flag is adopted. Ordinary library tiering/PGO with three-second
mixed warmup, >=1s managed build blocks and >=100ms query/native blocks, same
host lock/affinity, no quiet observer/concurrent diagnostics. Primary >=10% lower
small-uniform full queries than R15; every six-fixture query guard <=1.05x R15,
every build <=1.10x R15, and every original-relative build/query guard <=1.10x.
Report all twelve Rust cells and 10% margins; no universal precision/workload/
hardware claim, no replacement of earlier failures. Fresh independent, tiered/
fallback/legacy and full external-library evidence are still required for adoption.

R16 source, full public/held-out hardware/fallback tests, all 36 matched-caller
validations, and focused numerical/prefix/reference/GC checks pass. A supplemental
focused test adds explicit concurrent non-full-extent compact traversal (the
older concurrent oracle takes a full-extent copy); it also passes on/off. All
test/driver identities and prior logs are retained without replacing old tests.
Actual SearchCore is 720 bytes; FindSingleMatches 999 bytes, with eight-lane
VCMPLEPS/VCMPGEPS/VMOVMSKPS, initialized padded loads, valid-lane masks and
VZEROUPPER on return. Four MathF rounding helper calls occur in threshold paths;
no collection calls occur in discovery. No hardware cache/transition cause is
asserted. Reflection confirms both 1k fixtures use exact-single bounds, 17,408
local bounds bytes versus R15's 34,816. Larger fixtures and every hardware-off
case use fallback; the dispatch report's zero local bytes excludes fallback
storage and must not be read as zero index memory. Begin the frozen 72 jobs.

## R16 result and prospective conversion/live-state remedies

All 72 R16 jobs completed with exact outputs. Reject under its frozen gates:
small uniform query ratio 0.91943 (8.06% lower than R15, below 10% primary),
construction ratios 1.14121 uniform/1.12474 clustered. Uniform single build
17.211 versus Rust 16.767 us also loses a Rust cell; queries 11.173 versus
Rust 11.590 us. Eleven of twelve Rust cells won descriptively, not adoption.
Every query guard passes; the construction prepass is a material regression.

R17 (A11/V05/C18) fuses exactness checking with leaf storage: optimistically
choose single storage after checking the first input, convert each leaf box
once as a vector, compare its roundtrip, and store those same four floats. If
a later box fails, migrate all initialized float slots once to a new double
buffer, clear the single-buffer field in the constructor, and continue storing
exact doubles. Padding was initialized and previous endpoints were proved exact;
no uninitialized read or changed published state. Parent endpoints then select
validated leaves. Test failure at first/early/middle/last entries, including
<=16 entries where insertion order proves a genuinely late migration. Bad-
precision construction may temporarily allocate both buffers: explicit risk.

R18 (C18/C24/V05) reduces query live state. Actual R16 FindSingleMatches saves
XMM6..10 and has a 168-byte fixed frame plus its DFS stack. Replace four MathF
rounding-helper calls with finite-input-specialized integer bit steps, retaining
zero/infinity transitions and all focused boundary oracles. Use low lanes of
the four broadcast vectors for scalar containment instead of keeping duplicate
float locals live; fold comparison masks sequentially to reduce temporaries.
These changes jointly target redundant live state/call constraints; inspect
actual saves/calls rather than claiming a CPU-time share. Rectangle enforces
finite query inputs; cast-to-float overflow and signed zero remain covered.

Before observations freeze a small-fixture screening factorial: R15 control,
R16 base, R17 store, R18 live state, their combination, exact static Rust;
three blocks/two distributions = 36 processes, seed 191095. Same unchanged
caller and ordinary library tiering/PGO, warmup/calibration/lock/affinity.
R17 primary >=10% lower both small build medians than R16 and <=1.05x R15;
query guards <=1.05x R16. R18 primary >=10% lower uniform queries than R16,
clustered query <=1.05x R16, both builds <=1.05x R16. Combined must meet both
constructor/query primary/guards and report all four small Rust cells and 10%
margins. Full original/held-out/precision/migration/concurrency hardware-on/off
checks and actual code precede this screen. A screen pass never establishes the
six-fixture objective: selected source still needs fresh full-matrix guards,
independent/default/fallback/legacy confirmation and external competitors.

All R17/R18/combined builds pass full original/held-out tests and focused
precision, early/late migration, reference, GC, concurrent traversal and small
matched-caller checks with hardware on/off. Actual R18/combined discovery is
965 bytes, contains no MathF calls and saves no nonvolatile XMM registers,
versus R16's 999 bytes and XMM6..10 saves. Constructor diagnostic for R17 shows
one VC VTPD2PS conversion reused for roundtrip validation and VEXTRACTPS stores;
it is inlined into the actual 4424-byte Tier0-FullOpts constructor. Diagnostic
timings are excluded. Complete the frozen 36-process small-fixture screen;
no larger-fixture or adoption claim follows from screening alone.

## Refinement screen rejects R17 and R18

All 36 jobs complete and validate. Reject all source refinements. R17 builds
20.047/21.887 us versus R16 17.866/19.478 (1.1221/1.1237x), queries 10.652/
7.919 versus 10.824/7.747. R18 changes no constructor work and builds 17.921/
19.570; uniform query 10.989 (1.0153x, fails primary), clustered 7.503. Combined
builds 21.748/22.588, queries 10.484/8.337, failing both constructor and query
criteria. Smaller emitted live state did not establish the required elapsed
gain. Do not replace the R16 study's failed primary with the screen's different
R15/R16 contrast. No refinement is promoted; full-matrix flags remain false.

## R19 exact signed-short specialization protocol

Fixture inspection records exact hashes and coordinate properties separately
in coordinate-domain.json. Both 1k datasets are entirely integer coordinates
within signed-short range (uniform 0..1004, clustered 0..909); all 256 query
coordinates in each fixture are integer too. This is an eligibility observation,
not a fixture-name dispatch or permission to narrow arbitrary inputs.

R19 (M06/M07/M21/V03/A09): retain R16's checked construction prepass, but test
double->int32->double exactness plus whole-extent signed-short bounds. For
qualifying data use sixteen short lanes per AVX2 column; otherwise retain exact
double storage. No migration/fused-check refinement is included. After the
independent prepass, convert/pack each stored box once, with no saturation loss
because the domain was proved. Parent unions choose already-qualified endpoints.
The double extent rejects any query whose minimum exceeds short.MaxValue or
maximum is below short.MinValue. In discovery, clamp only the remaining outward
extremes and ceil/floor query thresholds to exact short integers. Do not reject
thin noninteger ranges globally. Four signed greater-than rejection vectors
OR together; their 0/-1 words pack to signed bytes in lane order and a 16-bit
movemask, then invert/mask only valid children before payload access. Padding
remains initialized. Requires AVX2; other ISA/capacity/large-count paths fallback.
Primary API evidence: https://learn.microsoft.com/en-us/dotnet/api/system.runtime.intrinsics.x86.avx2.comparegreaterthan?view=net-10.0
and the documented Sse2 signed-saturating pack/movemask overloads. These are
domain-conditional exact representations, not a relaxed numerical contract.

Full original/held-out tests plus focused neighboring/fractional queries at
short.Min/Max, zero/subnormal-double thresholds, out-of-domain/precision fallback,
vector tails, reference-prefix/GC/concurrent traversal checks run hardware on/off.
Validate all six fixture callers and actual 16-lane code before timing. Source
prepass, conversion/pack, integer thresholds and mask compression are falsifiers.
Freeze original main / R15 / short / exact static Rust, two small fixtures/three
blocks = 24 screening processes, seed 191096. Primary >=10% lower uniform full
queries than R15, clustered query <=1.05x R15; both builds <=1.05x R15 and >=10%
lower than original. Report all four Rust cells and their 10% margins. A passing
screen needs full six-fixture/default/independent/fallback/legacy and external-
library validation; it cannot establish the full goal or justify source adoption.

R19 complete original/held-out and focused signed-short/fractional/neighbor/
extreme/tail/fallback/reference/prefix/GC/concurrent checks pass hardware on/off,
as do all twelve six-fixture matched-caller validations. Actual discovery is
969 bytes with VPCMPGTW, VPACKSSWB and VPMOVMSKB; no collection calls. Owned
columns have 16 short values each, with initialized padding and valid-child
masks before access. Input-domain evidence confirms both small fixtures qualify.
Full build controller 82907 is terminal; begin the frozen 24-job screen. No
speedup follows from the smaller representation before the timing completes.

## R19 screen result

All 24 jobs complete with exact IDs/checksums. Query primary passes: uniform
10.318 versus R15 12.014 us (0.85883x), Rust 11.585 us (10.94% lower); clustered
7.182 versus Rust 10.427 us (31.12% lower). Construction fails decisively:
26.882/27.457 us versus R15 15.161/16.454 and Rust 16.787/20.466. Reject this
source under the declared screen; it wins only the two query cells. The small
representation is not evidence of fast construction. Preserve every observation.

Next diagnostic captures exact R19 constructor, Store and IsExactlyInt32 code
in a separate locked observer window to localize the substantial construction
cost before another source intervention. Do not attribute it to conversion,
packing, register spills, range checks or GC without actual code/intervention
evidence. This source could inform a separately named query-optimized class,
as the user previously authorized specialized implementations, but would need
complete explicit build/query tradeoff reporting and fresh full-matrix evidence;
no single-object or library-wide dominance claim is established yet.

## R20 constructor vector-formation cut

R19 actual 4149-byte Tier0-FullOpts constructor contains a leaf path with four
VMOVSD stores to rbp+A8/B0/B8/C0 immediately before VCVTTPD2DQ's 32-byte read
from rbp+A8. R17's fused float conversion has the same source-level address-
exposure risk. This is concrete generated-code evidence for M15/M25/C18, not
PMU evidence of forwarding stalls or a quantified hardware cause. AMD's primary
Zen3-family guide provides mechanism context, not target measurements:
https://docs.amd.com/v/u/en-US/56665 . The study does not use obsolete Family15h
latencies or attribute an assumed cycle count to this Ryzen 5950X.

R20 changes only vector formation at the exactness-check/store sites from
address-reinterpreting a rectangle temporary to Vector256.Create of its four
scalar fields. Apply separately to exact-short and R17 fused float sources;
all geometry, storage, public API, ownership and query logic stay identical to
their respective controls. Require actual constructor code to remove the
scalar-store/wide-reload leaf temporary before timing. If the JIT recreates it,
the intended mechanism is unsupported and must not be assumed. Direct register
packing could instead add shuffles, register pressure or worse code layout.

Full original/held-out and appropriate short/float/migration/reference/GC/
concurrent hardware-on/off checks and actual code precede observations. Freeze
R15 control / R19 short / short register-form / R17 float / float register-form /
exact static Rust, three blocks/two small fixtures = 36 jobs, seed 191097.
Primary each new source >=15% lower both construction medians than its own
control, both builds <=1.05x R15, both queries <=1.05x its own control. Report
all four Rust cells and 10% margins. Same ordinary library PGO/caller/host lock/
affinity/warmup/calibration, no quiet observer. A passing screen still needs
full six-fixture/independent/fallback/legacy/all-competitor evidence and review.

R20 both builds pass full and appropriate focused precision/migration/reference/
GC/concurrent hardware-on/off oracles and small matched callers. Actual short
constructor is 4108 bytes; the hot leaf conversion is formed with VUNPCKLPD /
VINSERTF128 directly from coordinate registers before VCVTTPD2DQ, replacing the
four scalar temporary stores and wide reload. The float register variant also
emits direct register formation. This establishes the intended code change,
not its hardware-event or wall-time contribution. Build controller 14363 is
terminal; begin the frozen 36-process observer-free screening window.

## R20 result and native finite-bound reduction candidate

All 36 jobs complete. Short register formation reduces construction by 30.81%
uniform/32.16% clustered, supporting a useful source transformation, not a
PMU-proved forwarding event. It still fails parity (1.1109/1.1448x R15), plus
uniform query guard 1.0699x despite identical query source; three Rust cells won.
Float register formation reduces builds 21.71%/12.38%, fails clustered primary/
parity and clustered query guard 1.2421x. Reject both under the frozen screen.
All old observations and source variants remain retained.

R21 (V06/C01/C18/R07) is a distinct native finite-coordinate reduction. Actual
constructor extent/leaf union loops emit repeated compare/NaN/signed-zero blend
sequences for each scalar Math.Min/Max. The old rejected R4 used general
Vector256.Min/Max, two full min/max accumulators, and address-reinterpreted
rectangle temporaries. Do not rerun R4 unchanged. New source uses direct register
formation and an AVX-native minimum of [minX,minY,-maxX,-maxY], then unfolds only
at the extent/leaf/parent reduction boundary. Validated rectangles guarantee
finite inputs. Native min may select a different sign of equal zero; these
private enclosing bounds are only used in numerical geometry and key encoding,
where equal signed zeros have the same behavior. Original payloads/entry bounds
are untouched. No public Rectangle.Union change or weakened numerical input API.
Validate zero/subnormal/extreme/fallback and all previous focused/core oracles.

Freeze R15 control / exact R20 short-register source / native bound reductions /
exact static Rust, three blocks/two small fixtures = 24 processes, seed 191098.
Primary >=20% lower both builds than R20 short-register, both <=1.05x R15,
both queries <=1.05x R20. Report all four Rust cells and >=10% margins. Full
checks and actual VMINPD reduction code precede timing. Same caller, ordinary
library PGO, warmup/calibration/affinity/host lock, no quiet observer. A passing
screen still requires the complete six-fixture and external-library audit.

R21 full original/held-out/focused short-boundary/reference/GC/concurrent and
all six matched-caller validations pass with hardware on/off. Actual constructor
is 3945 bytes and emits native VMINPD/XOR reductions in all three intended
regions, rather than rerunning the old general Vector256.Min/Max helper. Build
session 59317 is terminal. Begin the frozen 24-process quiet screen; no larger
fixture, universal numerical-bit-pattern or hardware-counter claim is implied.

## R21 result and independent full-objective confirmation

All 24 R21 observations complete. The >=20% mechanism primary fails: builds
are 17.04%/19.56% lower than short-register, not 20% in both. Keep its screen
pass false. Parity/query guards pass. Critically, the pre-existing Rust objective
has a positive small-fixture signal: uniform build/query 14.857/9.889 versus
Rust 16.759/11.592 us, clustered 15.492/7.595 versus 20.373/10.444. All four Rust
cells have >=10% lower time (11.35%,14.69%,23.96%,27.29%). R15-relative builds
are 5.28%/6.85% lower. These are exploratory small-data results, not adoption.

Tentatively freeze this exact source for a different, independently measured
parent-objective comparison: all six fixtures/all twelve Rust cells, with >=10%
lower complete-operation medians and every original-main guard <=1.10. This
does not lower or relabel the failed 20% contrast against a slower prototype;
it tests the original Rust objective against fresh original-main/native controls
on previously unused confirmation observations. No old/new cell or favorable-
run splice. Build all source files afresh and both normalized/legacy matched
callers, with full public/held-out/focused/hardware-on/off checks before timing.

Freeze goal-default: five shuffled blocks/original+candidate+static Rust/six
fixtures = 90 processes, seed 191099, ordinary library tiering/PGO, unchanged
unoptimized benchmark scaffolding, three-second mixed warmup. Subsequent separate
regimes: goal-fullopts (54 jobs, seed 191100), goal-fallback original/candidate
(36 jobs, seed 191101), goal-legacy original scalar Tedd consumer with Rust
(54 jobs, seed 191102, ordinary PGO). Same >=1s managed build / >=100ms queries
and retained-native blocks, exact fixture/runtime/source/dependency hashes,
host lock/affinity, no observer/concurrent diagnostics. Report each regime and
every loss; legacy data must not be replaced by normalized consumer gains.
All original-relative guards <=1.10; report >=10% Rust margins separately.
Full remaining-competitor matrix, concrete review/integration and final audit
remain required before the goal can be marked complete.

All 90 goal-default processes are terminal with exact outputs and group checks.
Fresh candidate wins all twelve complete-operation static Rust cells with at
least 10% lower medians; every original-relative build/64-query guard <=1.10.
Small uniform build/query is 14.720/10.294 us versus Rust 16.898/11.584 us
(12.89%/11.13% lower). Small clustered is 15.771/7.456 versus 20.345/10.428.
The earlier 4.4% query deficit is reversed in this new complete-operation epoch,
not causally decomposed into measured hardware events. Empty/sparse subgroup
counterexamples remain: native Rust wins many query0/query1 groups even though
candidate wins every complete 64-window operation. They are retained explicitly
in goal-default/disposition.json; do not claim every query shape is faster.
R21's earlier 20% mechanism gate remains failed. Source is not adopted and the
full competitor matrix is not complete. Continue the previously frozen separate
FullOpts/fallback/legacy regimes; no default observations are replaced.

All 54 goal-fullopts jobs complete, all output/group checks pass. Eleven of
twelve static Rust complete-operation cells win; uniform 1k construction is
16.783 us versus Rust 16.743 us, a 0.24% loss, so the frozen >=10%-every-cell
gate fails in this regime. All original-relative guards pass. Uniform query
batch is 9.517 versus 12.791 us. Keep the complete FullOpts failure; do not
substitute the default 14.720-us build into this table or rerun for a better
observation. Ordinary-runtime 12/12 remains a separate bounded result. Continue
the already-frozen fallback and legacy regimes; universal dominance unproved.

All 36 goal-fallback processes complete, exact IDs/timed-group sums pass, and
all twelve original-main whole-operation guards pass with hardware intrinsics
disabled. No Rust measurement or SIMD benefit is inferred for this regime.
Continue goal-legacy using the already-frozen scalar historical Tedd consumer.

All 54 goal-legacy jobs complete with exact IDs/timed-group checks. Two guards
FAIL: 10k uniform query batches 215.535 versus original 89.564 us (2.4065x),
and clustered 48.011 versus 42.931 us (1.1183x). Ten of twelve Rust aggregate
cells win; the normalized/default 12/12 cannot replace these legacy data.
This is a material adoption blocker despite unchanged large-fixture fallback
algorithm. Return to failure localization: inspect all observations and actual
timed caller/fallback tier/code before attributing it to traversal, PGO, GC,
or measurement load. No candidate adoption or broad ranking claim. Defer the
new full-competitor matrix until this counterexample has a controlled remedy
or a concrete explicit implementation tradeoff requiring a user decision.

Inspecting all retained observations, original uniform block2 also has a slow
query batch (246.2 us), while candidate uniform is slow in all three blocks.
Candidate clustered block2 is also much slower than its other two blocks.
This contradicts treating the 2.4065 median ratio as a stable unique algorithm
cost. It does not invalidate/exclude any observation. New diagnostic budget:
original/candidate x uniform/clustered x tiered-PGO/FullOpts = eight processes,
exact existing binaries/fixtures, host lock/affinity/runtime unchanged. Capture
actual Search/consumer/Prepared/group/calibration versions with JitDisasm.
All diagnostic stdout timings are excluded from the quiet comparisons. Record
source equivalence of the renamed original fallback and predictions in the
diagnostic protocol. Different code may motivate a controlled subsequent cut;
no repeated benchmark intended to replace the failed legacy phase.

The eight-process diagnostic is terminal and does not reproduce the 2.4065x
legacy deficit. This limits attribution: exact slow quiet-process code was not
captured and diagnostic output changes execution. Renamed fallback diff is only
class visibility. Actual uniform Tier1 scalar consumer is 491 bytes/original
versus 891/candidate, with candidate saving/restoring XMM6..9 and 232-byte frame
versus original 120-byte frame/no nonvolatile XMMs. Its scalar ID loop remains
inlined in both; no imaginary IEnumerator/MoveNext penalty is inferred. Candidate
consumer inlines both the unused small backend and the large fallback path.
This establishes code expansion, not the full median regression's cause.

R22 (C09/C18/R03): keep public Search as null-check/fallback dispatch; move only
the small backend's extent/contained-query checks into private SearchSmall with
NoInlining|AggressiveOptimization, matching existing SearchCore policy. The
large fallback, construction, geometry, result consumer and all harness flags
are unchanged. Predict reduced actual large-caller expansion/nonvolatile saves;
small-call overhead is a counterprediction requiring fresh full guardrails.
Before timing, full/focused/all-consumer/all-six-fixture hardware-on/off checks
and actual normalized/scalar 10k caller code. Screen only the counterexample
domain: original/R21/cut x normalized/legacy x uniform/clustered x three blocks
=36 jobs, seed191103, fixed same callers, ordinary PGO/3s warm, >=1s build and
>=100ms query calibration, same locked host/affinity/runtime/no observer.
Primary legacy uniform query median <=.95x R21; all cut/original build/query
guards <=1.10 and all normalized cut/R21 guards <=1.05. All observations stay;
nonreproduction does not authorize dropping the old failure. A passing screen
still requires fresh complete fixture/regime confirmation, construction remedy
for the FullOpts loss, external competitors, source review and integration.

R22 build session87041 is terminal. Full original/ExtraChecks/focused precision
and all24 consumer x fixture x hardware validations pass. Actual uniform 10k
scalar Tier1 consumer shrinks from R21 891 to505 bytes, frame232 to96 bytes,
with no nonvolatile XMM saves (R21 saves XMM6..9). Original is491 bytes/frame120.
The small branch is now a SearchSmall call while the fallback remains inlined;
the scalar enumeration loop remains unchanged. Normalized caller is775 bytes,
frame136/onlyXMM6 save. Intended code cut is established, wall-time benefit and
legacy-regression cause remain unproved. Begin the frozen36-process screen;
no diagnostics/builds/scans during its quiet window.

All36 R22 screen processes are terminal, exact checks pass. Primary passes:
legacy uniform cut76.251/R21 97.702 us, ratio.7804. Frozen screen nevertheless
FAILS: clustered legacy cut212.150/original44.279 us, ratio4.7912. Reject as a
performance remedy; no claim that removing nonvolatile saves solved the legacy
problem. Normalized guards pass (uniform queries1.0480x R21). Original uniform
legacy is itself234.791 us in this epoch versus89.564 in goal-legacy, while
R21 is97.702 versus215.535 previously. This repeated cross-arm slow/fast switch
is contradictory evidence against a stable source-algorithm explanation.
All observations are retained, not recategorized as invalid. No captured code
is uniquely bound to the slow quiet interval; tier/OSR, caller optimization,
ambient load, GC or AVX/SSE penalties are unproved alternatives.

Current gate: failure localization of scalar-consumer performance variability;
do not continue proliferating source candidates or publish a broad ranking
until the reproduction/observer limits are addressed. R21 default normalized
12/12 >=10% result is valid only in its recorded regime. R21 FullOpts1k uniform
build loses. R21 legacy and R22 targeted remedies fail guards. Production source
has no edits. Next controlled cut should distinguish scalar-list enumeration,
scalar-span enumeration and explicitly optimized scalar consumer using matched
original/R21 binaries, with actual code evidence, CPU-versus-wall block timing
and a frozen budget before data. Such a cut is caller/runtime research, never
a library-only speedup claim. Specialized classes returning the original large
backend directly remain an untested option authorized by the user. Full external
competitors, integration and cleanup remain outstanding; goal remains active.

## D23 caller/runtime localization

Resumed main8bd2428 clean; previous goal turn is progress (fresh confirmations,
retained contradictory failures, rejected R22, verified artifact checkpoint).
Personal lifecycle/DotNetLab gates reread. Lab workspace/profiles rediscovered
unchanged (workspace56ac7483d5f244c5bfeec9f6cfbb43fe, policy10ee442...); no
controller/profiler/native configuration changes. Fixed inherited COMPlus/DOTNET
tiering/QuickJit/MinOpts/Stress/R2R override checks found none in the host shell.
Continue external .NET10.0.13 dependency-library rig, not lab promotion.

Freeze D23 before data: exactly original/R21 library binaries, three scalar
consumer policies (historical list foreach, CollectionsMarshal span foreach,
AggressiveOptimization on the original consumer lambda with identical body).
No SIMD consumer here, no search/source changes. The attribute is a deliberate
runtime diagnostic: it bypasses initial tier and loses dynamic PGO according to
Microsoft's .NET10 API contract; it is not a production recommendation or a
library speedup. Windows GetThreadTimes measures user+kernel CPU accounting,
not hardware cycles. Primary contracts:
https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.methodimploptions?view=net-10.0
https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getthreadtimes

Add identical per-calibration-block CPU/thread/wall/GC-count observers to all
three callers, outside each repeated-action loop. Buffer observations and emit
after all timing; no per-query observer, profiler or diagnostic output in the
measured run. CPU counters include boundary work/OS granularity; process CPU
includes all target threads and is not query-method CPU attribution. Preserve
all calibration/final blocks and observer-inclusive allocation (not library
allocation). Query-group minimum300ms reduces coarse CPU accounting ambiguity;
construction remains>=1s, mixed warmup3s. Record actual process/start/affinity,
runtime/GC/ISA/control flags, warmup count and reflected lambda flags. Exact
IDs/timed checksums, both hardware dispatches, actual emitted optimized caller
precede36 fixed jobs: three shuffled blocks x three policies x two10k fixtures
x two libraries, seed191104. All stop/failure policies unchanged.

Predictions: if scalar-list enumeration/tiering is implicated, alternate scalar
policies may remove the slow class with identical traversal/results; if they
also vary, do not attribute it to the enumerator. Slow final block threadCPU/
wall>=.8 contradicts mostly waiting/descheduling; <=.5 requires wait/background
localization. These are coarse diagnostic distinctions, not statistical gates
or exact GC/JIT/stall attribution. No captured code is presumed bound to an
old slow quiet interval. D23 never replaces previous failures or qualifies
production adoption. After the fixed budget, use the evidence to choose the
next cut or a stable, explicitly disclosed full-application benchmark regime.

D23 build session27848 terminal: all24 policy/library/distribution/hardware
exact-result validations pass, including timed-group oracles. Actual R21 list
consumer Tier1 815bytes/frame192/XMM6..9 saves; span Tier1 894/frame232/same
saves; explicitly optimized original-body consumer FullOpts101bytes/frame32/no
nonvolatile XMM saves. Reflected method flags verify the attribute's actual
application. Preserve code-only output separately from36-process observations.
Before measurements, fix descriptive slow-class thresholds using prior retained
fast/slow ranges: complete64-query batch >150us uniform, >100us clustered.
They select no observations for exclusion and establish no statistical rate.
All classes/counters remain reported. Begin D23 under shared host lock; no
builds, scans, diagnostics, commits or external load initiated during the run.

D23 all36 processes terminal, exact IDs/group checks/flags pass. No slow class
reproduces (0/36 at frozen150/100us thresholds). List original/R21 uniform
83.042/86.611 us, clustered42.494/41.609; span73.397/75.399 and38.782/42.971;
explicit optimized84.556/80.254 and41.846/42.983. Final query threadCPU/wall>=.8
in142/144 blocks, <=.5 in0; this describes these normal blocks and cannot infer
the absent old slow blocks' CPU share. Nonreproduction across all policies means
no supported list-enumerator or tier cause; do not declare a remedy or replace
failed legacy guards. Longer300ms block duration and observation bundle both
differ from the old100ms quiet caller, so those factors require a controlled cut.

Freeze D24 before new data: two-factor diagnostic, original/R21 unchanged
libraries x two10k fixtures x three shuffled blocks x four caller regimes:
exact old caller100ms; only old caller query threshold300ms; D23 list-observer
caller threshold100ms; exact D23 list-observer caller300ms =48 jobs, seed191105.
The observation factor includes D23 clocks, buffered metadata and warmup count,
not a claim about one API's overhead. Three-second warmup/build>=1s unchanged.
All outputs/old failures/calibration/final blocks retained; no extra attempts
if the slow class is absent. Predictions: duration-associated variation differs
consistently between100/300ms at both observer states; observer-associated
variation differs between observation on/off at both durations. Interactions
or no slow reproduction prevent unique attribution. Same descriptive150/100us
slow thresholds, no exclusions/statistics/adoption gate, no source speedup claim.
Only two new caller builds; reuse exact old100ms and D23 observed300ms binaries.
Hardware-on/off exact checks and frozen content identities precede data. Read
actual source/library/runtime identity, not assumptions about equivalent PIDs.

D24 build75233 terminal: both newly built arms pass all16 exact-result/
timed-group/fallback checks. Identity checks bind quiet100 to the exact old
goal-legacy caller and observed300 to exact D23 list caller. Other source deltas
are only100/300ms query calibration constants. Begin the frozen48-process
diagnostic window with no concurrent scans/builds/commits/code capture.

D24 all48 processes terminal with exact outputs. Two slow observations are
captured, both original main in observed100 (uniform250.786us, clustered266.449).
Quiet100 original/R21 uniform77.858/78.917, clustered47.671/48.854; neither slow.
Other factor contrasts/interactions do not uniquely support duration or observer
as the cause. No exclusions or old-data substitution. Directly captured slow
query blocks show threadCPU/wall .879..1.097 (coarse accounting can exceed1),
processCPU comparable and zeroGC0/1/2 collections. These two slow intervals are
predominantly CPU execution, not waiting/descheduling/observed GC collections.
They do not identify code versions, instructions, frequency or cache events.
Earlier quiet slow blocks still lack such CPU evidence. See duration-observer-
cut/CPU.md and all calibration data. dotnet-trace is installed and available
for later sampled-stack localization; no capture or extra configuration occurred.

The reproduction/observer limits are now explicit: slow scalar execution can
occur in unchanged main itself, and R22 code reduction is no validated remedy.
Do not turn this into a claim that R21 is universally safe. Exercise the user's
previous authorization for specialized classes as a distinct architecture:
add CompactPackedRTree<T> with the exact frozen R21 small implementation, using
the original PackedRTree<T> as its fallback; keep every existing production
source file unchanged. Add nongeneric PackedRTree.Create<T> returning the shared
IReadOnlySpatialIndex. At construction, select compact only for count<2048,
default capacity16 and AVX2; otherwise return the original concrete PackedRTree
directly, avoiding the R21 wrapper on large indexes. Selection uses available
construction information, no foreknowledge of queries or precomputed answers.

This is an isolated-source prototype, not application to production. Before any
new timing: assert original source hashes, full original tests, full tests rebound
to Compact, short-precision/reference/concurrency oracles, explicit selection/
argument/prefix/batch contracts at0/1/16/17/1000/2047/2048/2049 and capacities
4/5/16/31/128, all six fixtures with normalized/legacy consumers and hardware
on/off. Inspect actual large caller code. No new performance claim or timing
budget exists yet. Construction refinement remains separate; after baseline
architecture verification, freeze its comparison/guardrails before new data.

Specialized build57154 terminal. All original/compact-rebound/full held-out,
precision, selection/argument/prefix/batch, and24 consumer/fixture/hardware
oracles pass. Original source hashes remain byte-identical. Actual10k scalar
factory caller uses original PackedRTree.SearchLevel,508bytes/frame120/no
nonvolatile XMM saves; normalized750bytes/frame136/onlyXMM6 save. There is no
inlined Compact search path in this large caller. This proves architecture/code
selection, not a performance win or absence of runtime/host variability.

User steering: consider other-app CPU/memory interference, then run tests High
priority. External contention was not ruled out by threadCPU near wall: SMT,
cache, bandwidth and effective-frequency contention still consume thread time.
Read-only topology confirms16physical/32logical CPUs, benchmark logical2 shares
core with3; monitor assigned31 on another physical core. About71GiB physical
memory available of128GiB, existing High-performance power scheme. CIM inventory
queries were denied (not interpreted as zero); native topology/psutil available.
No app stopped/reprioritized/affined, no global setting changed.

First full-process four-sample host pilot was itself expensive (~70% one CPU
on last interval), so reject it as a continuous observer. Preserve its outputs
in the active workspace; no benchmark overlapped. Revised pilot takes process
inventories only before/after a one-Hz lightweight CPU/memory/disk sampling
window, on own BelowNormal process/core31. Four-second window uses .015625CPU s
of4.009wall s (~.39% of one logical CPU, coarse accounting). Process inventory
CPU is outside the sampling window. Data shows other apps active but does not
establish causal interference or measure cache/bandwidth. Do not equate abundant
free RAM with absent bandwidth contention. No command lines/environments read.

Priority pilot: four fixed owned workers (factory selection, original and
specialized exact-fixture checks, native diagnostic) all complete. Windows
GetPriorityClass on retained process handles reports0x80 High before and after,
GetProcessAffinityMask4; native/.NET outputs valid. Native pilot timings are
diagnostic only. Common run helper adds an opt-in high_priority flag, default
unchanged, and retains actual creation/exit/priority/affinity/user/kernel CPU
identity. User-authorized priority applies equally to all future competing
benchmark workers, not a hidden .NET-only advantage.

Freeze R26 specialized-high-default before data: original/R21/specialized/exact
static Rust x all six fixtures x three shuffled blocks =72 jobs, seed191106.
All workers High/affinity4, ordinary PGO/three-second managed mixed warmup,
>=1s managed construction/>=100ms managed query/native blocks. Normalized
consumer unchanged; specialized differs only by factory construction route.
Full source/runtime/input/dependency identities and old observations retained.
Goal gate: all12 specialized/Rust whole-operation medians<=.90; every original
guard<=1.10 and every small specialized/R21 build/query guard<=1.05. No claim
that this confirms FullOpts, scalar legacy, fallback performance or all other
competitors. One-Hz separate-core host observer, no target profiler/disassembly.
Report SMT sibling busy>10%, physical available<10%, coverage/interval alignment,
other-app phase CPU and monitor cost. Do not exclude/silently repeat exposed
observations, subtract observer cost, or splice old/new epochs. Observer window
CPU>1% one logical flags quality failure with all data still retained. Pure
before/after inventories occur outside the entire benchmark window. No other
builds/scans/diagnostics/commits during it. High priority is no guarantee against
cache/bandwidth/SMT interference or all-app scheduling variability.

R26 all72 workers terminal (exec38890 exit0), each exact-output oracle passes.
Retained Windows handles report High0x80 and affinity4 for every .NET/Rust
worker. Initial class is requested in CreateProcess; around-communicate handle
queries are not continuous samples, and a short child can already have exited
before the first query. Do not claim continuous priority or code-version capture.

Fresh specialized normalized comparison passes12/12 >=10% static Rust margins,
all original <=10% regression guards and all small R21 <=5% guards. Minimum
Rust time reduction12.346% (1k uniform complete queries); 1k uniform build
14.685 vs16.772us, complete queries10.163 vs11.594us. 1k clustered build16.038
vs20.357, queries7.512 vs10.449us. Small clustered construction is4.892% slower
than R21, narrowly within its5% guard; preserve that cost rather than infer
factory overhead causality. Largest original whole-operation regression is
10k uniform queries+5.661%, within10%. Larger factory instances return the
unchanged original type; phase differences are not claimed source improvements.
All subgroup/min/max observations remain in summary.json and samples.json.

Host observer completed575 samples, .859375CPU s /576.030wall s =.149% of one
logical CPU (<=1% quality gate passes). Median interval1.001675s, max1.031582s;
minimum approximate whole-worker lifetime coverage99.9984%. Logical3, sharing
benchmark logical2's physical core, exceeds10% busy in372/575 samples, max93.8%;
63/72 workers overlap at least one such interval. Available physical memory
minimum70.45GiB, none below10%. Substantial observed sibling activity prevents
a contention-free claim; available RAM does not measure memory bandwidth.
Preserve other-app phase CPU observations and all per-worker host alignment.
No exposure-based exclusions, cell replacements, repeated favorable samples,
causal slowdown inference or observer-cost subtraction. One-Hz lifetime overlap
includes startup, validation, warmup and calibration and is not query-only
exposure. Process inventories can omit processes exiting before final inventory;
no effective-frequency/cache/bandwidth/PMU measurement exists.

R26 is a successful High-priority normalized-consumer research epoch, not an
all-competitor or universal-workload result. FullOpts, scalar legacy and disabled
intrinsics performance confirmations of this additive architecture remain;
earlier R21/R22 failed guards remain failed. No production source changed and
no adoption/publication follows. Next gate: these matched confirmations, then
any isolated construction refinement justified by their failure evidence.

Checkpoint provenance: incremental reproduction-20261019-r26.zip preserves280
paths/145 unique blobs,1,364,442bytes, SHA256
b7682f6e3b3e1dc7110845e0467807f7f725ec9290334e51dc8ba77ca56c398f.
All archive entries, sizes and hashes verified after writing; parent R22 archive
hash checked and retained. Includes exact new callers/libraries/source/focused
checks and both host-observer pilots, including the rejected expensive pilot.
Python syntax, R26 disposition assertions, whitespace and unchanged src checks
pass. Original checkout/integration branch remains main; no task worktree or
branch exists. Active workspace D:\Workspaces\AI\rtree-close-gap-20261019 remains
needed for remaining confirmations; no cleanup of active evidence, remote push,
website update or production implementation adoption occurred.

Continuation starting3acd3d4/main with clean checkout; prior turn classifies as
progress (R26 completed and analyzed with archived evidence). DotNetLab workspace
and profiles rediscovered unchanged, policy10ee442b0300c37f26b8b08596dc910e6b4995b77dbbf88bf880752b7727824e.
Keep qualified external rig for native comparison/dependency-library treatment;
do not claim DotNetLab entry-assembly normal-build promotion or unsupported .13
capture generally. No controller/profile/host configuration changed.

Freeze R27 specialized-high-confirmation before measurements:144 High-priority
workers =54 normalized FullOpts +54 original scalar consumer with ordinary
tiering/PGO +36 normalized hardware-disabled FullOpts. Each fixture/mode has
three workers; exact original/specialized and static Rust (except disabled-ISA
guard-only regime). Shared shuffled order seed191107, all six fixtures, actual
OS class/affinity4 and exact output validation retained. Binary/input/runtime
hashes must equal validated builds/R26, original source hashes unchanged. No
new library/caller compilation in this phase; not fresh-build promotion.

R27 per-regime gates: FullOpts and scalar legacy each require all12 complete
operation medians <=.90x current matched Rust; all three regimes require every
specialized/original build/complete-query ratio <=1.10. Retain query subgroups,
all earlier failures and all new observations. No retry/sample expansion or
exposure-based exclusion, old/new splicing or observer-cost subtraction. The
shared one-Hz host observer has the same <=1% one-logical-CPU quality gate and
SMT/memory exposure reporting as R26, bounded2400 samples, on logical31 at
BelowNormal. No scans/builds/diagnostics/commits during the entire frozen run.
Existing three-second mixed warmup applies to scalar tiered workers only;
retained FullOpts/fallback consumers use their exact existing calibration.
Outcome falsifier: any margin/guard failure prevents adoption claims and routes
to the specific construction/query/caller mechanism rather than a favorable
regime substitution. Scope remains all competitors and complete integration;
these are runtime/consumer confirmations, not the final competitor matrix.

R27 exec3972 terminal exit0: all144 workers exact-output/High/affinity checks
pass, no retries/exclusions. All three performance-regime gates FAIL. FullOpts
wins12/12 Rust cells but only11/12 have>=10% margin (1k uniform construction
15.736 vs16.756us =6.09% lower time); original guards fail10k uniform queries
67.512/55.698 =1.2121 and100k uniform build3691.088/3300.909 =1.1182.
Scalar legacy wins9/12 Rust cells; loses1k uniform queries12.231/11.655,
1k clustered queries10.571/10.506 and10k uniform queries238.913/76.403.
The latter also fails original guard238.913/87.188 =2.7402. Fallback original
guards fail1k clustered queries10.255/8.494 =1.2074 and10k uniform73.026/65.269
=1.1188. Additive architecture preserves original bytes/type on large/fallback
inputs but does not establish cross-process performance equivalence. Do not
claim it remedied the original failure or substitute passing R26 cells.

R27 host observer .1409% one logical CPU passes1% quality limit;930 samples,
max interval1.010933s and minimum worker coverage99.9980%. Sibling logical3
>10% busy514/930 samples, max77.6%;123/144 workers overlap, available memory
minimum70.41GiB, no<10%-available samples. Whole-process overlap is not method
or query-block attribution. Relevant10k uniform legacy observations include
original300.001/85.177/87.188us and specialized328.467/238.913/69.829us. Thus
unchanged main can also produce the slow class in this exact epoch. Neither
High priority nor keeping original large code eliminates it. Sibling activity
is recorded but no single exposure threshold explains every observation;
retain CPU-time/prior no-GC evidence and avoid assigning a hardware cause.

Next failure-localization gate: capture sampled CPU stacks and all emitted
consumer/JIT versions in a bounded diagnostic run. Identify whether a captured
slow case spends time in result consumption, traversal or another runtime path.
This is diagnostic observation, not a guard replacement; fresh quiet performance
confirmation remains necessary after any justified remedy. Construction prefix
work reduction remains a separate candidate, not a cure for scalar variability.

Freeze D28 before capture: tool qualification pilot (one specialized10k uniform
scalar process), then exactly six diagnostic workers (original/specialized x3,
shuffled seed191108). New diagnostic callers preserve D24 observed100 scalar
body/loops, add UTC interval stamps and main OS thread identity outside loops;
specialized construction uses the existing factory. Exact retained libraries,
three-second mixed warmup, High/affinity4. Build/validate all8 fixture/hardware
combinations before qualification; no library source changes. Installed
dotnet-trace10.0.731102 interface inspected. EventPipe dotnet-common plus
dotnet-sampled-thread-time,10ms process sampling interval,64MiB buffer, maximum
one-minute capture, output<=128MiB. Collector Normal on logical31, targetHigh
logical2; own tool identities recorded. Named diagnostic port suspends owned
runtime until capture attaches; no arbitrary-process attachment or native
profiler configuration. Startup/validation/warmup observations retained.

All JitDisasm versions for consumer/query/search/run retained separately from
stdout. Offline TraceEvent reader resolves managed stacks without native symbol
downloads, records event loss, sample addresses and relevant method load events.
UTC markers approximately align sampled main-thread stacks to >=100ms final
and calibration blocks; boundaries are not exact per-operation timestamps.
Frozen descriptive slow class remains complete64-query batch>150us. Samples
identify observed frames, not CPU-seconds/calls/complete instructions; this
EventPipe profile samples managed threads, not kernel on-CPU events. No native
PMU/clock/cache claim. Six-job budget fixed regardless of reproduction; retain
absent-slow/incomplete/lost evidence rather than expanding it or replacing R27.
Primary sources: Microsoft diagnostic-port/dotnet-trace documentation and
Microsoft PerfView TraceEvent programmer guide, URLs in the frozen protocol.

D28 build62913 initially failed only offline reader compilation (explicit
FastSerialization interface reference required); all8 caller checks had passed.
Retain failed log, add existing installed dependency, complete reader build.
Qualification pilot82264 completes with226 sampled-thread events and no reported
loss. Initial TraceLog conversion strips method-load bookkeeping; preserve its
JSON and raw trace, reprocess that same trace with KeepAllEvents (no new target
run).64 relevant method records then bind five consumer versions/ranges. Actual
main-thread median sample cadence31.434ms despite requested10ms; final100ms
blocks have few samples. No assumption of actual100Hz or complete CPU coverage.

D28 frozen six workers exec86964 terminal exit0, all exact outputs/High/affinity
checks pass and no reported event loss. Slow class reproduces once: specialized
000268.684us. All19 final consumer-bearing samples map to QuickJitted364bytes;
only one109byte OSR version is additionally present, no full Tier1 consumer
version. Traversal SearchLevel samples map to Optimized code (24 occurrences,
including recursive frames). All four slow query-group threadCPU/wall .968..1.028,
GC0/1/2 counts zero. Other five observations75.860..92.266us map all91 final
consumer-bearing samples to OptimizedTier1 (478/491bytes). Slow consumer disasm
calls List.GetEnumerator/MoveNext and OSR patchpoint helpers; optimized code
inlines scalar enumeration. This is actual sampled code-version association,
not previously hypothetical code-bloat attribution or hardware stall proof.
It does not yet identify why promotion was delayed or quantify all overhead.

Verified v10.0.13 CoreCLR source declares TC_CallCountingDelayMs100 and
TC_DelaySingleProcMultiplier10; startup-like activity can perpetually postpone
counting/higher-tier JIT, with multiplier for single-CPU affinity. Configuration
source alone does not prove this mechanism caused D28. Freeze D29 diagnostic
cut: same exact callers/libraries/clocks/profiler/code observer, High/affinity4,
original/specialized x default versus only DOTNET_TC_CallCountingDelayMs=0 x3
workers =12, seed191109. No preexisting overrides for the relevant delay/tiering
knobs allowed. No retries, extra samples, exclusions or performance-guard
replacement. Require every zero-delay worker <150us with observed consumer
frames all OptimizedTier1, plus a reproduced default >150us/QuickJitted case to
support the proposed delay contrast; absent control reproduction is inconclusive.
Any treated slow/QuickJitted case falsifies the proposed remedy. This runtime
configuration experiment is no library speedup or default-runtime adoption.

D29 exec74061 terminal exit0, all12 captures correct, High/affinity4 and no
reported event loss. No slow class in either arm; descriptive batch range
78.326..111.914us. Thus frozen contrast is inconclusive: absent default slow
control precludes a validated delay remedy. Several treated samples contain
no separate consumer frame (possible inlining; not direct optimized-consumer
evidence). Preserve that unavailability rather than relax the predefined gate.
Do not set zero-delay globally, adopt it as a library fix, or attribute all past
anomalies to the same cause. D28's direct QuickJitted-versus-Tier1 association
remains supported for its actual captured slow/fast cases. Actual requested
cadence10ms yielded main-thread median~31ms, so sample shares are descriptive.

Next concrete source candidate M02: bounded construction scratch in the small
compact constructor. Inspection finds transient int[Count] ordering and
uint[Count] keys when workspace is null; both fully written before reading,
not retained in fields. Count<2048 is already enforced before this path. At
2047 entries their combined16,376bytes plus4,384byte extents and4,096byte sort
histogram imply a maximum24,856bytes of explicit live constructor/sort scratch
(excluding ordinary frames/alignment/probes). Evaluate replacing only these
two temporary heap arrays with stack spans; workspace/fallback behavior remains
unchanged. Stack initialization/probing may offset GC/allocation savings, so
no speedup assumed and no SkipLocalsInit/unsafe delta bundled. Preserve complete
semantic/reference/concurrency/precision checks, actual constructor code and
held-out small-input builds/queries. R27's 1k uniform FullOpts construction win
is only6.09%; a further~4.2% reduction is needed for the fixed10% Rust margin.
This candidate is unimplemented and unmeasured at this checkpoint. Prefix-only
Hilbert encoding remains a separate work-reduction alternative, not bundled.

Checkpoint reproduction-20261019-r29.zip contains175 paths/164 unique blobs,
6,859,521bytes, SHA2567290b0c7e7e8cc704acb44316dd340026e1c49d94fe8202cbda6e589e49964af.
Every archive blob/path/size/hash read-back verified and parent R26 archive
hash checked. Raw pilot/D28/D29 EventPipe files, exact diagnostic callers,
reader dependencies and R27 host records are preserved; ETLX conversion caches
are excluded. Existing R22/R26 parent archives remain required for full replay.
No active benchmark/controller capture remains. Integration stays on original
main; production src remains unchanged, no task worktree/branch and no remote
push/publication. Active workspace D:\Workspaces\AI\rtree-close-gap-20261019 is
still required for the goal's remaining source experiments and confirmations.

Checkpoint validation: Python syntax and authoritative completed144/6/12-worker
records verified, D28 final faster-consumer sample count91 checked directly,
D29 inconclusive disposition asserted, production src diff empty. Source/docs
staged whitespace check passes. Raw JIT output retains5,574 native-format
whitespace findings and is deliberately not normalized, preserving artifact
hashes. No performance/adoption gate is inferred from these repository checks.

Continuation starts5baaaf6/main clean. Previous turn is progress: completed
R27 and D28/D29 with direct sampled code-tier evidence, all failures retained.
DotNetLab workspace/profile identities revalidated unchanged (same policy10ee
442b0300c37f26b8b08596dc910e6b4995b77dbbf88bf880752b7727824e); qualified
external rig still required for dependency-library source/native comparison.
No host/controller/profile reconfiguration. Re-read M02 registry and official
C# stackalloc contract (https://learn.microsoft.com/dotnet/csharp/language-reference/operators/stackalloc).
Primitive buffers must be fully written before reading; memory lifetime is
constructor activation, stack is bounded, workspace path preserved. No unsafe,
SkipLocalsInit, algorithm/query/factory or runtime-delay change is bundled.

Freeze R30/M02 before new candidate data: copy exact validated specialized source,
change only conditional int[Count]/uint[Count] temporaries to stackalloc spans.
Reuse exact normalized/legacy caller binaries and unchanged original sources;
all count>=2048/nondefault/disabled-ISA fallback and workspace APIs preserved.
Full original/compact/precision/reference/selection checks on/off, both consumers
all6fixtures on/off, workspace small fixtures on/off, exact allocation-delta
oracle at0/1/16/17/1000/2047/2048 with/without exclusive workspace. Keep escaping
constructed objects during allocation observation; no forcedGC. At1k expect
8,048 fewer heap bytes without workspace, zero difference with workspace. Code
inspection of actual FullOpts constructor must verify bounded stack behavior,
initialization/probe overhead and removed scratch heap allocations. Diagnostic
code timings never enter the later performance screen.

Fixed screen:60 High-priority workers, same affinity4, three blocks x ordinary
mixed3s PGO/FullOpts x two1k distributions x baseline/stack/staticRust/baseline-
workspace/stack-workspace, seed191110. All .NET/Rust exact outputs and OS identity
retained; native warm/calibration unchanged. Primary: FullOpts uniform null-
workspace construction stack/baseline<=.95. Every baseline-relative default/
FullOpts construction/complete64-query guard, both workspace policies, <=1.05.
Eight null-workspace operation/regime/distribution Rust margins are separately
reported and require<=.90 for that goal component; cannot substitute for a
failed primary/guard. Three workers per cell do not prove independence or
significance. No retries/exclusions/sample expansion, old/new splicing or
observer-cost subtraction. Use same separate-core one-Hz host observer and<=1%
one-logical-CPU quality gate/SMT/memory reporting as R26. No target profiler,
disassembly or TC_CallCountingDelay override in timing. Source remains isolated;
this is no production adoption or all-competitor confirmation. Failed source
gate rejects M02 and routes to separate prefix-only Hilbert work reduction.

R30 build82568 terminal exit0. Full original/compact/selection/precision checks
on/off, both consumers all6fixtures on/off, workspace fixtures on/off pass.
Exact allocation oracle passes all14 count/workspace combinations. At1k baseline
22,008bytes/build vs stack13,960; both workspace13,960. At2047 baseline44,520
vs stack28,088; workspace28,088 unchanged. Original production source identities
unchanged. Actual FullOpts Compact<int> constructor3,962bytes/frame408 with
dynamic stack areas; JIT emits repeated push-zero initialization loops for the
two added spans and existing extents area, and five remaining heap-array helper
sites for conditional entry copy/owned nodes/bounds/values. This verifies the
source/heap mechanism and exposes stack initialization cost, not a speedup.
No SkipLocalsInit added. Begin frozen60-worker quiet High-priority screen;
no scans/builds/diagnostics/commits during its measurement window.

R30 exec13314 terminal exit0, all60 output/priority/affinity checks pass. M02
primary FAIL: FullOpts uniform constructor14.338us vs baseline13.693 =1.04706,
4.706% slower rather than>=5% faster. All16 <=5% original-relative guards pass.
Default uniform construction13.515 vs14.624 (-7.58%); default clustered14.436
vs16.086 (-10.25%). FullOpts clustered14.839 vs14.789 (+.34%). Exact allocation
saving remains8,048bytes, but does not imply speed in every regime. All8 small
Rust margins>=10% pass; cannot replace the failed source primary. M02 rejected,
not retained in the next source candidate. No posthoc SkipLocalsInit bundling.
Host453 samples, .124% one-logical CPU observer gate passes; sibling3>10% busy
75/453, max100%,18/60 workers overlap. Available RAM>=69.32GiB; none<10%.
Whole-worker coverage>=99.998%, max interval1.003s. No causal contention or
actual runtime-tier claim from quiet observations; old epoch cells not replaced.

R31/A01-C09 hypothesis: SmallBucketOrder.Sort reads only key bits22..31, but
PackedKeyEncoding currently calculates the entire32-bit Hilbert transform.
Before interleaving, the transform uses bitwise operations and right shifts;
output top5 bits depend only on input top5 bits, constants become31. Eight-bit
prefix stages cannot contribute at those positions, and their preceding A/B
results become dead. Spread's first8-bit stage also vanishes for5-bit inputs.
Compute the exact five-bit transform on ix>>11/iy>>11, interleave10 bits and
shift left22. Original floating-point quantization/order of operations stays
byte-identical. Stable bucket order, node layout, payloads and query behavior
must match; discarded low22 bits were never read. Workspace contents remain
exclusive scratch and subsequent constructors overwrite every active slot.

A pure scalar mathematical transcription checks25,600 cell/lower-bit boundary
cases against original16-bit encoding with zero differences. This is correctness
evidence only, not target runtime or speed. New C# SmallKeyEncoding duplicates
the existing quantization and only changes final scalar/eight-lane encoding;
SmallHilbertPrefix reduces prefix operations directly, with no table/gather,
unsafe code, floating-point reassociation, stack scratch or public API change.
Original full encoder/large fallback source remains unchanged. Prove in target
C# via1,025,600 scalar pairs, all1024 SIMD cells,72 complete quantization/tail/
extent/stable-order cases on/off, plus all R30 semantic/reference/fallback/
workspace/consumer tests. Allocation differences must be zero at all14 cases.
Inspect actual emitted fill/encode/constructor code before quiet measurements.

Freeze R31 prefix-keys-screen before implementation data: same60-worker design
as R30, baseline exact specialized backend, prefix-only candidate, unchanged
Rust, both workspace policies, default/FullOpts, both1k fixtures, three blocks,
seed191111. Primary FullOpts uniform null-workspace constructor prefix/baseline
<=.95, every construction/complete64-query guard <=1.05,8 Rust margins<=.90
separately reported. Same High/affinity4, host observer/quality, warmup/calibration,
no exclusions/retries/sample expansion/old-new substitution, no TC delay override.
Actual allocation/work reduction is not a speedup claim. Any failed primary or
guard rejects source adoption; a passing screen still requires independent
confirmation and complete competitor/application coverage. Current src untouched.

R31 build98454 terminal exit0. All original/compact/focused/numeric/reference/
selection/fallback/consumer/workspace checks pass. Independent linked-source
prefix oracle passes1,025,600 scalar pairs, all1024 SIMD cells,72 complete
quantization/tail/extreme/degenerate extent/stable-order cases, both hardware
on/off. All14 allocation count/workspace checks show zero difference; no M02
scratch change retained. Baseline and candidate source identities bound.

Separate locked baseline code capture completes before timing. Actual FullOpts
eight-lane encoder: old605bytes/132 emitted instructions/four8-bit shifts vs
prefix472bytes/102 instructions/no8-bit shifts. Static counts include prologue/
epilogue and establish neither cycles nor complete constructor cost. The exact
scalar/SIMD five-bit rewrite survives optimization; original full encoder remains
available for all large/general paths. Begin frozen60-worker quiet comparison
with unchanged calibration/runtime/host policy; no concurrent task scans/builds/
diagnostics/commits, no target profiler or delay override.

R31 exec62332 terminal exit0, all60 workers exact-output/priority/affinity
checks pass. Primary FAIL: FullOpts uniform15.661 vs15.667us =.999679, essentially
unchanged rather than>=5% lower. Three guards FAIL: FullOpts clustered null-
workspace construction17.500/15.767 =1.10991, complete queries7.443/6.648
=1.11960; workspace complete queries7.255/6.738 =1.07667. Default uniform
improves16.327/20.107 construction and11.443/13.073 queries, but cannot replace
failed guards or primary. Rust component5/8; uniform default build/query and
FullOpts construction miss>=10% margin. Prefix-only source rejected; scalar/
SIMD equivalence, exact stable ordering and code reduction remain true. No
cause is assigned to query regressions despite unchanged query source/order.

R31 host423 samples, observer.162% one logical CPU gate passes; sibling3>10%
busy283/423, max100%,56/60 workers overlap. Worker coverage>=99.998%, max
interval1.484s; available physical RAM>=66.10GiB, no<10% cases. R30 versus R31
also changes baseline observations materially, so no cross-epoch source gain
or variance claim follows. Three-process medians and no profiler are not proof
of precision/steady state. All observations and rejected sources retained.

Next gate is measurement precision before more implementation proliferation.
Prespecify identical-binary A/A controls under current logical2 and one quieter
physical core, with no other-app priority/affinity/termination or global setting
changes. Select that core solely from retained R31 per-logical CPU data, not
candidate timings: exclude physical cores containing logical2 or monitor31;
minimize median(max logical busy per core), then mean(max busy), then core mask;
choose its lowest logical CPU. No selection based on later A/A performance.
Keep raw selection scores, topology and policy. Placement is a new epoch;
neither successful controls nor a future source result replace old failures.

Prospective A/A budget:72 High workers =two placements x default/FullOpts/native
x two1k distributions x labelsA/B x three blocks. A and B launch exactly the
same managed specialized baseline or exact native Rust binary/dependencies;
labels have no code/config difference. Freeze a shared shuffled order/identities
before execution; no source candidate in this precision gate. Per placement,
all12 construction/complete64-query B/A median ratios must be between.95 and
1.05 to qualify that epoch for5% comparisons. Report regimes independently,
all observations, exact outputs, sampled host exposure and observer quality.
No retries/selection/exclusions or favorably chosen replacement core. If the
preselected quiet placement fails, precision remains unqualified rather than
searching cores until a pass. Actual code-tier state remains unobserved during
quiet A/A; default warmup is not asserted to prove Tier1. Source adoption and
the complete competitor matrix remain unfinished.

Core policy selects logical16 (sibling17, physical mask196608), target affinity
65536, from423 retained R31 samples. Selected core median max logical busy1.6%,
mean10.153%; all candidate-core scores retained in aa-core-selection.json.
This is selection from prior host load, not a quiet-core guarantee or measured
placement improvement. No A/A worker has executed yet. Monitor31 remains on a
different physical core. Future placement-specific exposure must be derived
from each worker's actual mask, with no other-app control changes.

Unimplemented source leads after precision qualification: the small stable
bucket scatter completely overwrites order, so the initial identity-order
stores in key Fill are redundant for this constructor (full radix callers still
need them). A small-specific quantization helper could omit those stores/length
checks. A fused quantization/prefix pass could remove the intermediate key pass,
but vector-width mismatch and register pressure may offset memory savings.
Neither is measured/retained or a reason to skip the A/A gate. Existing bounded
stack zeroing is another measured-code clue, not permission to bundle a
SkipLocalsInit change or claim its gain. Parent objective remains active.

Checkpoint provenance: reproduction-20261019-r31.zip contains347 paths/159
unique blobs,1,581,046bytes, SHA256
a0a98bf503a5f2c10a0e3579ef2dc97e8a22004bc44ad2c78cce26b05c9d0fc6.
Every path/blob/size/hash read-back verified; parent R29 archive hash checked.
Exact candidate sources/libraries/callers/oracles, workspace/allocation helpers
and both host windows preserved. Existing R22/R26/R29 parent archives remain
required for full replay. All task-owned workers/observers terminal. Original
checkout/integration branch main, no task branch/worktree; active workspace
D:\Workspaces\AI\rtree-close-gap-20261019 remains required for A/A precision
and unfinished full-goal confirmation. No production source, remote push,
website or package publication changed. Failed experiments are research evidence,
not integrated production optimizations.

Checkpoint checks: all Python drivers parse; both60-worker completion/sample
sets and rejection dispositions verified; frozen driver/rig hashes match their
actual source files; selected core and source sample/topology identities bound.
Production src diff empty. Staged source/docs whitespace passes;324 generated
native JIT whitespace findings retained byte-for-byte. No check here overrides
failed performance gates or asserts the still-unexecuted A/A result.

Continuation begins3cd6cab/main clean; previous turn is progress (two completed
construction studies, independent correctness/code evidence and rejected gates).
Re-read lifecycle/DotNetLab/guided process; workspace/profiles rediscovered
unchanged, same policy10ee442b0300c37f26b8b08596dc910e6b4995b77dbbf88bf880752b7727824e.
Continue qualified external native/dependency-library rig; no controller/profile
changes, no source candidate or library build in this precision phase.

Implement R32 previously frozen A/A budget with seed191112 and a shared shuffled
order across placements. Both A/B labels use identical absolute paths/commands/
environments, not separate copied assemblies. Exact managed baseline/caller,
all managed DLL dependencies, Rust, runtime and fixture identities checked.
Old placement logical2/mask4; preselected logical16/mask65536, sibling17; only
owned parent/child process affinities change. Extend High rig to set/verify each
job's mask; existing callers without a mask retain4. Existing observer on31
samples all logical CPUs unchanged; actual per-worker sibling derived from
retained topology/handle mask, not monitor's nominal target-core field. Preserve
historical rig sources through main3cd6cab and phase snapshots/hashes.

Qualification before main budget: exactly two owned High workers on mask65536,
managed validate-only and native static-worker diagnostic (timings excluded).
Verify actual0x80/mask65536 and exact outputs before72 control processes. No
preexisting TC delay/aggressive-tiering override allowed. Default original3s
warmup/PGO, FullOpts and native calibration unchanged. No target profiler/code
observer, no other-app control or global machine setting changes. Per-placement
all12 B/A whole-operation medians must be in[.95,1.05] plus observer<=1% one
logical CPU. No retry, exclusion, additional samples or alternate core if the
selected core fails. This is a bounded descriptive control gate, not a measured
confidence bound, observed steady-state Tier1 or universal benchmark precision.

R32 placement pilot completes: managed validate-only/native diagnostic actual
High0x80 and affinity65536 verified, exact outputs pass. Main exec13401 completes
all72 frozen workers (exit0) before a later turn interruption; resumed work
revalidates completed.json and disposition, does not restart the run. All exact
outputs/priority/affinity identities pass. Neither placement meets full A/A gate.
Logical2 passes11/12; only default uniform complete queries fails10.589/10.049
=1.05369. Logical16 passes9/12: default uniform build14.221/13.415=1.06013,
queries9.515/10.355=.91891, native clustered build20.325/22.891=.88792. Thus
identical-binary alias medians differ by up to5.37% and11.21% respectively.
FullOpts controls pass all4 cells on both cores; native controls pass logical2
but not16; default controls fail both. Preserve declared per-regime findings,
without treating them as an overall placement qualification or changing gates.

R32 host489 samples, observer.147% one-logical CPU gate passes, max interval
1.007s, worker lifetime coverage>=99.998%, available physical RAM>=68.02GiB.
Actual sibling exposure28/36 workers on each placement. Across entire phase,
sibling3>10% busy180/489 max90.6%; sibling17>10% busy119/489 max78.5%.
No pressure<10% available and no causal cache/frequency/bandwidth inference.
No replacement cores, exclusions, extra samples or source ranking. The prior
rejected source studies stay rejected under their protocols; A/A data limits
causal interpretation of small differences rather than repairing them.

User input requested asynchronously: availability of a quiet period, dedicated
benchmark machine or continued current load, explicitly no automatic app closure.
No answer received at this checkpoint. Continue independent harness preparation;
do not infer authority to stop/reprioritize other applications from silence.

Concrete measurement-policy weakness: managed warmup exercises index Build/Query
but not the exact measurement callbacks; native constructor blocks target100ms
versus managed1s. D28 directly captured unpromoted consumer code after existing
warmup. Prepare a new matched protocol with complete callback priming, deferred
formatting and longer blocks. Both original protocol and new policy must remain
separately identified; no startup/throughput conflation or library-speedup claim.
Pinned retained geo.zip/static.zip and compiler toolchain are present; dependency
source directories/rlib caches were not restored, so verify archive hashes and
build paths before reconstructing an equivalent native worker. No competitor
version substitution or premature execution of uninspected dependency scripts.

R33 preparation protocol before any new timing: unchanged original/specialized
library DLLs, normalized/scalar consumers; new worker Measure/Cycle plumbing
only. Preserve original index operations, complete materialization, every-ID
checksum consumption and independent64-window ID-set oracle. Run both languages
with mixed3s warmup, then two complete callback cycles with100ms calibration
per operation and1250ms settling after each; Sleep API primed before cycles.
Measured construction targets1s and each16-query group300ms. Use the same cycle/
callback source call sites for priming/measured work; no MethodImpl annotations,
runtime delay override, source candidate or forcedGC. Buffer all15 final records
and format/serialize after measured work, retaining primer data distinctly.
Only measured5 CSV rows are eligible for later comparisons. Record clocks are
outside timed loops and not per-operation latencies. Settling does not assert
Tier1 or absent CPU/cache/frequency contention. Callback/runtime qualification
and fresh A/A gate must pass before source comparisons; no old/new replacement.

Build/validate all four managed backend/consumer combinations against all6
fixtures on/off (48 cases). Native wrapper reuses exact retained lib.rs, Cargo
manifest/lock, pinned geo/static archives and unsafe_optimizations feature;
release native CPU, thinLTO, one codegen unit, panic abort retained. Add exact
timed-group checksum oracle to native alongside its existing ID-set oracle.
Source-only preparation/fetch does not execute dependency build scripts; list
and inspect them and resolved output/configuration paths before offline build.
Real installed Rust/Cargo executables used directly, all Cargo/target/temp
storage beneath active task workspace; no rustup/global environment change or
repository Cargo.lock mutation. Harness changes are a new regime and may affect
generated code; they are not attributed as library-only optimization gains.

R33 preparation completed: four fresh managed callers link the exact retained
original/specialized library DLLs; all48 fixture/consumer/ISA validations pass.
Native pinned archives, manifest/lock and backend lib.rs verified; eight build
scripts and called probe support inspected before offline native release build.
Resolved compiler/linker/Cargo paths and effects retained, all18 native backend/
fixture validations pass. Three High-priority smoke workers (default, FullOpts,
native) pass all15 record/target/CSV/exact-output checks. Smoke is diagnostic
only; its exact policy driver is preserved and hash-checked. No source adoption.

R33 prospective precision study: exactly72 workers, seed191113; placements4 and
65536 fixed by R32 selection, default/FullOpts/native,1000 uniform/clustered,
A/B aliases, three blocks. A/B use identical absolute executable, arguments,
dependencies, inputs, environment, High priority and placement. New primed
callback protocol throughout, including mixed3s for both managed regimes and
native. Validate all15 records per process and retain primers separately; only
measured construction/complete64-query batches enter descriptive medians.
Per placement require all12 B/A ratios in[.95,1.05] and observer<=1% one logical
CPU. Report per-regime outcomes without substituting them for the full gate.
One fixed order, no retries/exclusions/extra samples/replacement cores. Exact
oracles, actual OS priority/affinity and runtime identity are mandatory. No
profiler, disassembly, build, scan or concurrent owned work during measurement;
shared host mutex throughout, unchanged1Hz observer on logical31. Current
external load remains uncontrolled; no authority to close/change other apps.
This assesses the new protocol, does not repair earlier failed studies, prove
Tier1, establish statistical precision bounds or imply any library speedup.

R33 exec8485 completes once, exit0, all72 workers/360 measured rows/1080
phase records pass exact oracles, schema, requested High0x80, actual affinity
and managed runtime/tiering identity. No profiler or other owned measurement
ran concurrently. All72 validated.json records are retained. Precision gate
fails both placements: logical2 passes8/12, logical16 passes11/12. Logical2
failures: default uniform queries B/A=.916725; FullOpts uniform build=.942497,
clustered build=1.107091, clustered queries=1.126899. Logical16 failure: native
clustered queries=1.147794 (12.623 versus10.997us per complete64-query batch).
Managed default/FullOpts controls pass all8 logical16 cells, native passes all4
logical2 cells; do not combine favorable regimes across placements into a pass.
Neither complete placement qualifies. Largest alias differences12.69%/14.78%.

R33 observer1456 samples, .141% of one logical CPU (quality pass), lifetime
coverage>=99.999%, max interval1.121s, available RAM>=68.47GiB, no<10%-available
samples. All36 workers on each placement overlap sibling>10% busy during their
whole process lifetime. Sibling3>10% in664/1456 phase samples (max100%);17 in
451/1456 (max81.7%). These whole-process1Hz observations include validation,
warmup, priming and calibration; they neither isolate final timed blocks nor
prove CPU/cache/frequency interference caused the alias differences. No PMU/
bandwidth/effective-frequency evidence or observer-cost subtraction.

Disposition: matched callback priming/longer native blocks did not establish
the required full precision on this loaded host. Both old R32 and new R33
failures stand; no repeat/sample extension/new core/source ranking/adoption.
High priority alone does not resolve the4.4% attribution question. A quiet or
dedicated host remains the next measurement requirement; the earlier optional
host-setting question has no supplied answer. No other applications changed.
Research checkpoint integrates on original main; src untouched. Active task
workspace remains needed for the unresolved parent research and replay; preserve
new source/binary/dependency provenance before any eventual workspace cleanup.

R33 immutable replay archive verifies209 paths/179 unique blobs, including all
four managed callers and exact dependencies, pinned prepared native sources,
21 Cargo.lock-checksummed registry crates/sparse metadata and exact native exe.
Archive3,053,918 bytes SHA256
52e789d64dac75eaefbdcc7eb4c15b95e4879fab5b5a2e618c9ea77ee1796564;
parent chain R31->R29->R26->R22 retained. Compilation intermediates/SDK binaries
excluded; exact toolchain identities/build arguments and all raw host/worker
records are durable. No owned observer/benchmark remains running after R33
exec8485 terminal exit0. Python/source/protocol/archive checks precede local
integration; no remote push is part of this checkpoint. Workspace is retained
because the parent research is unresolved, not treated as a completed task.
