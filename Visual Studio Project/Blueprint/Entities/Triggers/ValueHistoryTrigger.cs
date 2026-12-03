// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    /// <summary>A declaration that records the last changed value per source row and UTC date.</summary>
    internal sealed record ValueHistoryTrigger(string Name, Type Source, Type History, string SourceValue, string HistoryForeignKey, string HistoryDate, string HistoryValue,
        ValueHistoryMinimum? Minimum = null);

    /// <summary>The target, UTC window and inclusion of the current value for a maintained minimum.</summary>
    internal sealed record ValueHistoryMinimum(string Target, int Days, bool IncludeToday = true);
}
