// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Pipelines
{
    /// <summary>
    /// Runs asynchronous steps in registration order using the same context for each step.
    /// </summary>
    /// <typeparam name="T">The type of context passed to each step.</typeparam>
    public sealed class BlueprintPipeline<T>
    {
        private readonly List<BlueprintPipelineStep<T>> fSteps = new List<BlueprintPipelineStep<T>>();
        private readonly object fRegistrationLock = new object();
        private readonly Func<BlueprintPipelineStep<T>, Exception, bool>? fContinueOnError;
        private bool fIsRegistrationClosed;

        /// <summary>
        /// Creates an empty pipeline that stops on the first failure unless the caller handles it.
        /// </summary>
        /// <param name="continueOnError">Receives the failed step and its exception. Return true to continue or false to rethrow. Cancellation always stops the run.</param>
        public BlueprintPipeline(Func<BlueprintPipelineStep<T>, Exception, bool>? continueOnError = null)
        {
            fContinueOnError = continueOnError;
        }

        /// <summary>
        /// Appends a step before the first run starts.
        /// </summary>
        /// <param name="step">The step instance shared by all runs of this pipeline.</param>
        /// <exception cref="ArgumentNullException">The step is null.</exception>
        /// <exception cref="InvalidOperationException">The pipeline has already started its first run.</exception>
        public void AddStep(BlueprintPipelineStep<T> step)
        {
            ArgumentNullException.ThrowIfNull(step);

            lock (fRegistrationLock)
            {
                if (fIsRegistrationClosed)
                {
                    throw new InvalidOperationException("Steps must be registered before the first pipeline run.");
                }

                fSteps.Add(step);
            }
        }

        /// <summary>
        /// Closes registration and awaits each step in order. Separate runs can execute concurrently.
        /// </summary>
        /// <param name="context">The context passed to every step in this run.</param>
        /// <returns>A task that completes when all steps have finished or their failures have been handled.</returns>
        /// <exception cref="ArgumentNullException">The context is null.</exception>
        /// <exception cref="OperationCanceledException">A step canceled the run.</exception>
        /// <exception cref="Exception">A step failed and the caller did not choose to continue, or the error handler failed.</exception>
        public async Task RunAsync(T context)
        {
            ArgumentNullException.ThrowIfNull(context);

            // Close registration under the same lock as AddStep so all runs can read the list without holding the lock.
            lock (fRegistrationLock)
            {
                fIsRegistrationClosed = true;
            }

            foreach (BlueprintPipelineStep<T> step in fSteps)
            {
                try
                {
                    await step.RunAsync(context).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException && fContinueOnError != null)
                {
                    if (!fContinueOnError(step, exception))
                    {
                        throw;
                    }
                }
            }
        }
    }
}
