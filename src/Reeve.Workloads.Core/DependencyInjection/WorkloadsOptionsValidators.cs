using Microsoft.Extensions.Options;
using Reeve.Workloads.Core.Providers;
using Reeve.Workloads.Core.Update;
using Reeve.Workloads.Core.Watch;

namespace Reeve.Workloads.Core;

[OptionsValidator]
internal sealed partial class WorkloadReconcilerOptionsValidator : IValidateOptions<WorkloadReconcilerOptions>;

[OptionsValidator]
internal sealed partial class WorkloadWatchOptionsValidator : IValidateOptions<WorkloadWatchOptions>;

[OptionsValidator]
internal sealed partial class WorkloadProviderTimeoutOptionsValidator : IValidateOptions<WorkloadProviderTimeoutOptions>;

[OptionsValidator]
internal sealed partial class WorkloadUpdateWalkOptionsValidator : IValidateOptions<WorkloadUpdateWalkOptions>;

[OptionsValidator]
internal sealed partial class WorkloadRetainedScanOptionsValidator : IValidateOptions<WorkloadRetainedScanOptions>;

[OptionsValidator]
internal sealed partial class WorkloadUpdateHistoryOptionsValidator : IValidateOptions<WorkloadUpdateHistoryOptions>;

[OptionsValidator]
internal sealed partial class WorkloadRepairsOptionsValidator : IValidateOptions<WorkloadRepairsOptions>;

[OptionsValidator]
internal sealed partial class WorkloadsEngineHostingOptionsValidator : IValidateOptions<WorkloadsEngineHostingOptions>;
