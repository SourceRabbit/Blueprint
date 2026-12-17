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
        private readonly object fStepsLock = new object();
        private readonly AsyncLocal<bool> fIsExecutingStep = new AsyncLocal<bool>();
        private readonly Func<BlueprintPipelineStep<T>, Exception, bool>? fContinueOnError;
        private int fActiveRuns;

        /// <summary>
        /// Creates an empty pipeline that stops on the first failure unless the caller handles it.
        /// </summary>
        /// <param name="continueOnError">Receives the failed step and its exception. Return true to continue or false to rethrow. Cancellation always stops the run.</param>
        public BlueprintPipeline(Func<BlueprintPipelineStep<T>, Exception, bool>? continueOnError = null)
        {
            fContinueOnError = continueOnError;
        }

        /// <summary>
        /// Waits for active runs to finish, then appends the step for subsequent runs.
        /// </summary>
        /// <param name="step">The step instance shared by all runs of this pipeline.</param>
        /// <exception cref="ArgumentNullException">The step is null.</exception>
        /// <exception cref="InvalidOperationException">A step or its error handler tried to register a step on its own running pipeline.</exception>
        public void AddStep(BlueprintPipelineStep<T> step)
        {
            ArgumentNullException.ThrowIfNull(step);

            lock (fStepsLock)
            {
                while (fActiveRuns > 0)
                {
                    // A step cannot wait for its own run to finish.
                    if (fIsExecutingStep.Value)
                    {
                        throw new InvalidOperationException("A running step cannot add steps to its own pipeline.");
                    }

                    Monitor.Wait(fStepsLock);
                }

                fSteps.Add(step);
            }
        }

        /// <summary>
        /// Awaits each step in order. Separate runs can execute concurrently.
        /// </summary>
        /// <param name="context">The context passed to every step in this run.</param>
        /// <returns>A task that completes when all steps have finished or their failures have been handled.</returns>
        /// <exception cref="ArgumentNullException">The context is null.</exception>
        /// <exception cref="OperationCanceledException">A step canceled the run.</exception>
        /// <exception cref="Exception">A step failed and the caller did not choose to continue, or the error handler failed.</exception>
        public async Task RunAsync(T context)
        {
            ArgumentNullException.ThrowIfNull(context);

            // Count runs under the lock so no thread needs to hold it across an await.
            lock (fStepsLock)
            {
                fActiveRuns++;
            }

            bool previousContext = fIsExecutingStep.Value;
            fIsExecutingStep.Value = true;
            try
            {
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
            finally
            {
                fIsExecutingStep.Value = previousContext;
                lock (fStepsLock)
                {
                    fActiveRuns--;
                    if (fActiveRuns == 0)
                    {
                        Monitor.PulseAll(fStepsLock);
                    }
                }
            }
        }
    }
}
