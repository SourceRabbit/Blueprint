// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Pipelines
{
    /// <summary>
    /// Runs synchronous steps in registration order using the same context for each step.
    /// </summary>
    /// <typeparam name="T">The type of context passed to each step.</typeparam>
    public sealed class BlueprintPipeline<T>
    {
        private readonly List<BlueprintPipelineStep<T>> fSteps = new List<BlueprintPipelineStep<T>>();
        private readonly ReaderWriterLockSlim fStepsLock = new ReaderWriterLockSlim(LockRecursionPolicy.SupportsRecursion);
        private readonly Func<BlueprintPipelineStep<T>, Exception, bool>? fContinueOnError;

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

            if (fStepsLock.IsReadLockHeld)
            {
                throw new InvalidOperationException("A running step cannot add steps to its own pipeline.");
            }

            fStepsLock.EnterWriteLock();
            try
            {
                fSteps.Add(step);
            }
            finally
            {
                fStepsLock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Executes each step in order. Separate runs can execute concurrently.
        /// </summary>
        /// <param name="context">The context passed to every step in this run.</param>
        /// <exception cref="ArgumentNullException">The context is null.</exception>
        /// <exception cref="OperationCanceledException">A step canceled the run.</exception>
        /// <exception cref="Exception">A step failed and the caller did not choose to continue, or the error handler failed.</exception>
        public void Run(T context)
        {
            ArgumentNullException.ThrowIfNull(context);

            fStepsLock.EnterReadLock();
            try
            {
                foreach (BlueprintPipelineStep<T> step in fSteps)
                {
                    try
                    {
                        step.Run(context);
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
                fStepsLock.ExitReadLock();
            }
        }
    }
}
