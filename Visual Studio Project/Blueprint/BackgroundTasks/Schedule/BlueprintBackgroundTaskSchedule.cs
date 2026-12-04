// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.BackgroundTasks.Schedule
{
    /// <summary>Calculates scheduled executions of a background task.</summary>
    public abstract class BlueprintBackgroundTaskSchedule
    {
        private bool fRunOnRegistration;

        /// <summary>Finds the first execution strictly after the specified time.</summary>
        /// <param name="after">The time after which to find an execution.</param>
        /// <param name="activatedAt">The active schedule's starting point.</param>
        /// <returns>The next execution time in UTC, or null if no date is available.</returns>
        public abstract DateTimeOffset? CalculateNextRunTime(DateTimeOffset after, DateTimeOffset activatedAt);

        /// <summary>Returns a schedule whose first execution is due at registration.</summary>
        /// <returns>The schedule configured for the registration run.</returns>
        internal abstract BlueprintBackgroundTaskSchedule WithRegistrationRun();

        /// <summary>Applies the task's registration setting without modifying a shared schedule.</summary>
        /// <param name="runOnRegistration">Whether the first execution is due at registration.</param>
        /// <returns>A schedule with the requested registration setting.</returns>
        internal BlueprintBackgroundTaskSchedule ConfigureRegistration(bool runOnRegistration)
        {
            return runOnRegistration ? WithRegistrationRun() : CopyWithRegistrationRun(false);
        }

        /// <summary>Calculates a due time for registration or a later scheduling pass.</summary>
        /// <param name="after">The current time.</param>
        /// <param name="activatedAt">The schedule's starting time.</param>
        /// <param name="isRegistration">Whether the task is being registered.</param>
        /// <returns>The execution time in UTC, or null when no execution is scheduled.</returns>
        /// <exception cref="InvalidOperationException">A regular execution time is not in the future.</exception>
        internal DateTimeOffset? CalculateScheduledRunTime(DateTimeOffset after, DateTimeOffset activatedAt, bool isRegistration)
        {
            if (isRegistration && fRunOnRegistration)
            {
                return activatedAt.ToUniversalTime();
            }

            DateTimeOffset? nextRunAt = CalculateNextRunTime(after, activatedAt);
            if (nextRunAt.HasValue && nextRunAt.Value <= after)
            {
                throw new InvalidOperationException("A background service schedule must return a future execution time.");
            }

            return nextRunAt?.ToUniversalTime();
        }

        /// <summary>Copies the schedule if its registration setting needs to change.</summary>
        /// <param name="runOnRegistration">Whether the first execution is due at registration.</param>
        /// <returns>The schedule with the requested setting.</returns>
        private protected BlueprintBackgroundTaskSchedule CopyWithRegistrationRun(bool runOnRegistration)
        {
            if (fRunOnRegistration == runOnRegistration)
            {
                return this;
            }

            BlueprintBackgroundTaskSchedule copy = (BlueprintBackgroundTaskSchedule)MemberwiseClone();
            copy.fRunOnRegistration = runOnRegistration;
            return copy;
        }
    }
}
