// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.BackgroundTasks.Schedule;

namespace Blueprint.BackgroundTasks
{
    /// <summary>Defines a background task's work, description, status, and schedule.</summary>
    public abstract class BlueprintBackgroundTask
    {
        private readonly string fName;
        private readonly string fDescription;
        private readonly bool fRunOnRegistration;
        private volatile BlueprintBackgroundTaskSchedule fSchedule;
        private volatile EBlueprintBackgroundTaskStatus fStatus = EBlueprintBackgroundTaskStatus.Idle;

        /// <summary>Sets the task name, description, and initial schedule.</summary>
        /// <param name="name">The task name.</param>
        /// <param name="description">The task description.</param>
        /// <param name="schedule">The initial schedule.</param>
        /// <exception cref="ArgumentException">The name is empty.</exception>
        /// <exception cref="ArgumentNullException">No name, description, or schedule was provided.</exception>
        protected BlueprintBackgroundTask(string name, string description, BlueprintBackgroundTaskSchedule schedule)
            : this(name, description, schedule, false)
        {
        }

        /// <summary>Sets the task name, description, schedule, and registration behavior.</summary>
        /// <param name="name">The task name.</param>
        /// <param name="description">The task description.</param>
        /// <param name="schedule">The initial schedule.</param>
        /// <param name="runOnRegistration">Whether the schedule makes the task due on registration.</param>
        /// <exception cref="ArgumentException">The name is empty.</exception>
        /// <exception cref="ArgumentNullException">No name, description, or schedule was provided.</exception>
        protected BlueprintBackgroundTask(string name, string description, BlueprintBackgroundTaskSchedule schedule, bool runOnRegistration)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(description);
            ArgumentNullException.ThrowIfNull(schedule);
            fName = name;
            fDescription = description;
            fRunOnRegistration = runOnRegistration;
            fSchedule = schedule.ConfigureRegistration(runOnRegistration);
        }

        /// <summary>
        /// Performs synchronous work. Override this method for synchronous tasks or RunAsync for asynchronous tasks.
        /// </summary>
        /// <exception cref="NotSupportedException">The task does not provide a synchronous implementation.</exception>
        public virtual void Run()
        {
            throw new NotSupportedException("This task does not implement Run. Use RunAsync for asynchronous tasks.");
        }

        /// <summary>
        /// Runs the task to completion. The default implementation invokes the synchronous Run override.
        /// </summary>
        /// <returns>A task representing all work for this execution.</returns>
        /// <exception cref="NotSupportedException">Neither Run nor RunAsync is implemented.</exception>
        public virtual Task RunAsync()
        {
            Run();
            return Task.CompletedTask;
        }

        /// <summary>The fixed task name.</summary>
        public string Name
        {
            get
            {
                return fName;
            }
        }

        /// <summary>The description of the task's purpose.</summary>
        public string Description
        {
            get
            {
                return fDescription;
            }
        }

        /// <summary>The execution status, updated internally while managing the task.</summary>
        public EBlueprintBackgroundTaskStatus Status
        {
            get
            {
                return fStatus;
            }
            internal set
            {
                fStatus = value;
            }
        }

        /// <summary>The execution schedule, which can be replaced according to user settings.</summary>
        /// <exception cref="ArgumentNullException">No schedule was provided.</exception>
        public BlueprintBackgroundTaskSchedule Schedule
        {
            get
            {
                return fSchedule;
            }
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                fSchedule = value.ConfigureRegistration(fRunOnRegistration);
            }
        }
    }
}
