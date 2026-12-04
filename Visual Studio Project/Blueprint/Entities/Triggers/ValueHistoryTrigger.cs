// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    /// <summary>A declaration that records the last changed value per source row and UTC date.</summary>
    internal sealed record ValueHistoryTrigger(string Name, Type Source, Type History, string SourceValue, string HistoryForeignKey, string HistoryDate, string HistoryValue,
        ValueHistoryMinimum? Minimum = null, string? ChangeFlag = null);

    /// <summary>The target and UTC window for a maintained minimum that includes today.</summary>
    internal sealed record ValueHistoryMinimum(string Target, int Days);
}
