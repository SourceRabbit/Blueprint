// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    internal enum ERowTriggerEvent
    {
        Insert,
        Update,
        Delete
    }

    internal sealed record RowTriggerRule(string Name, Type Source, string Property, ERowTriggerEvent Event, IReadOnlyList<ParentMinimumStep> Steps);

    internal sealed record ParentMinimumStep(Type Parent, string ForeignKey, string HistoryDate, string Target, int Days, bool IncludeToday);
}
