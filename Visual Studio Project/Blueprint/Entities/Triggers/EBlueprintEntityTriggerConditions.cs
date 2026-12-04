// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    /// <summary>Specifies a data change that can activate an entity trigger.</summary>
    public enum EBlueprintEntityTriggerConditions
    {
        Insert = 1,
        Update = 2,
        Delete = 4
    }
}
