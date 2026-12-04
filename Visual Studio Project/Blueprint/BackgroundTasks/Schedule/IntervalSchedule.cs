// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.BackgroundTasks.Schedule
{
    /// <summary>Schedules executions at fixed intervals from activation.</summary>
    public sealed class IntervalSchedule : BlueprintBackgroundTaskSchedule
    {
        private readonly TimeSpan fInterval;

        /// <summary>Sets the positive repetition interval.</summary>
        /// <param name="interval">The interval, with the first execution after it has elapsed.</param>
        /// <exception cref="ArgumentOutOfRangeException">The interval is not positive.</exception>
        public IntervalSchedule(TimeSpan interval)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
            fInterval = interval;
        }

        /// <summary>Calculates the next interval boundary, skipping those that have passed.</summary>
        /// <param name="after">The time after which to find an execution.</param>
        /// <param name="activatedAt">The starting point from which intervals are measured.</param>
        /// <returns>The next execution time in UTC, or null if it exceeds the date range.</returns>
        public override DateTimeOffset? CalculateNextRunTime(DateTimeOffset after, DateTimeOffset activatedAt)
        {
            long elapsedTicks = after.UtcTicks - activatedAt.UtcTicks;
            long intervalCount = elapsedTicks < 0 ? 1 : elapsedTicks / fInterval.Ticks + 1;
            long remainingTicks = DateTimeOffset.MaxValue.UtcTicks - activatedAt.UtcTicks;
            if (intervalCount > remainingTicks / fInterval.Ticks)
            {
                return null;
            }

            return new DateTimeOffset(activatedAt.UtcTicks + intervalCount * fInterval.Ticks, TimeSpan.Zero);
        }

        /// <summary>Schedules the registration run and keeps the configured interval for later runs.</summary>
        /// <returns>The schedule configured for an immediate registration run.</returns>
        internal override BlueprintBackgroundTaskSchedule WithRegistrationRun()
        {
            return CopyWithRegistrationRun(true);
        }

        /// <summary>The interval between scheduled executions.</summary>
        public TimeSpan Interval
        {
            get
            {
                return fInterval;
            }
        }
    }
}
