// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    /// <summary>The ordered steps of one update trigger.</summary>
    internal sealed record TriggerSequenceRule(string Name, IReadOnlyList<TriggerSequenceStep> Steps);

    internal abstract record TriggerSequenceStep(ValueHistoryTrigger History);

    internal sealed record WriteValueHistoryStep(ValueHistoryTrigger History) : TriggerSequenceStep(History);

    internal sealed record MaintainHistoryMinimumStep(ValueHistoryTrigger History, ValueHistoryMinimum Minimum) : TriggerSequenceStep(History);
}
