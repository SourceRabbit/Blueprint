// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Pipelines
{
    /// <summary>
    /// Defines one asynchronous step in a <see cref="BlueprintPipeline{T}"/>.
    /// </summary>
    /// <typeparam name="T">The type of context passed to each step.</typeparam>
    /// <remarks>
    /// Concurrent runs can call the same step instance. Keep per-run state in the context or in local variables.
    /// </remarks>
    public abstract class BlueprintPipelineStep<T>
    {
        /// <summary>
        /// Processes the context for the current pipeline run.
        /// </summary>
        /// <param name="context">The context supplied by the caller.</param>
        /// <returns>A task that completes when this step finishes.</returns>
        public abstract Task RunAsync(T context);
    }
}
