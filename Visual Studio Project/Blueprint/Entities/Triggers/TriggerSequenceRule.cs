// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    /// <summary>The ordered steps of one update trigger.</summary>
    internal sealed record TriggerSequenceRule(string Name, Type Source, string SourceValue, IReadOnlyList<TriggerSequenceStep> Steps);

    internal abstract record TriggerSequenceStep;

    internal abstract record ValueHistorySequenceStep(ValueHistoryTrigger History) : TriggerSequenceStep;

    internal sealed record WriteValueHistoryStep(ValueHistoryTrigger History) : ValueHistorySequenceStep(History);

    internal sealed record MaintainHistoryMinimumStep(ValueHistoryTrigger History, ValueHistoryMinimum Minimum) : ValueHistorySequenceStep(History);

    internal sealed record UpdateFieldStep(string Target, object? Value) : TriggerSequenceStep;
}
