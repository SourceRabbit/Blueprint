// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.BackgroundTasks
{
    /// <summary>The current execution status of a background task.</summary>
    public enum EBlueprintBackgroundTaskStatus
    {
        /// <summary>The task is not running.</summary>
        Idle,

        /// <summary>The task has started an execution.</summary>
        Running
    }
}
