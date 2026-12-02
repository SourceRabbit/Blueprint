// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    /// <summary>A declaration that copies a value from the first source row associated with each target.</summary>
    internal sealed record FirstValueTrigger(string Name, Type Source, Type Target, string ForeignKey, string OrderBy, string Value, string TargetProperty);
}
