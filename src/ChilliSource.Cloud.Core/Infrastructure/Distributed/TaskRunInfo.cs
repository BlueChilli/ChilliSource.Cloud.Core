using System;
using System.Threading;

namespace ChilliSource.Cloud.Core.Distributed
{
    /// <summary>
    /// Describes one run of a task: when it started and, for a recurrent task, when its previous run started.
    /// </summary>
    public sealed class TaskRunInfo
    {
        private readonly Lazy<DateTime?> _previousStartedAt;

        /// <summary>
        /// Creates run information with a known previous start time, for tests and callers outside the task manager.
        /// </summary>
        /// <param name="id">The SingleTasks Id of this run.</param>
        /// <param name="recurrentTaskId">The RecurrentTasks Id this run belongs to, or null for a single task.</param>
        /// <param name="startedAt">When this run started (UTC).</param>
        /// <param name="previousStartedAt">When the previous run of the same recurrent task started (UTC), or null if there was none.</param>
        public TaskRunInfo(int id, int? recurrentTaskId, DateTime startedAt, DateTime? previousStartedAt)
            : this(id, recurrentTaskId, startedAt, () => previousStartedAt)
        {
        }

        internal TaskRunInfo(int id, int? recurrentTaskId, DateTime startedAt, Func<DateTime?> loadPreviousStartedAt)
        {
            Id = id;
            RecurrentTaskId = recurrentTaskId;
            StartedAt = AsUtc(startedAt);
            _previousStartedAt = new Lazy<DateTime?>(() => AsUtc(loadPreviousStartedAt()), LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// <summary>
        /// The SingleTasks Id of this run.
        /// </summary>
        public int Id { get; }

        /// <summary>
        /// The RecurrentTasks Id this run belongs to, or null for a single task.
        /// </summary>
        public int? RecurrentTaskId { get; }

        /// <summary>
        /// When this run started (UTC). Stored as SingleTasks.LastRunAt.
        /// </summary>
        public DateTime StartedAt { get; }

        /// <summary>
        /// When the previous run of the same recurrent task started (UTC), whatever its outcome.
        /// Null for a single task or for the first run still on record.
        /// Read from the database the first time it is used, then kept for the rest of the run.
        /// </summary>
        public DateTime? PreviousStartedAt => _previousStartedAt.Value;

        /// <summary>
        /// True when this run started at or after <paramref name="sinceUtc"/> and the previous run started before it,
        /// i.e. this is the first run since that time. Use it to do work once per slot (e.g. once a day at 17:00) from a
        /// task that runs more often: a run delayed past the slot still does the work, and later runs don't repeat it.
        /// </summary>
        /// <param name="sinceUtc">Start of the slot (UTC).</param>
        public bool IsFirstRunSince(DateTime sinceUtc)
        {
            if (StartedAt < sinceUtc) return false;

            var previous = PreviousStartedAt;
            return previous == null || previous.Value < sinceUtc;
        }

        private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

        private static DateTime? AsUtc(DateTime? value) => value == null ? (DateTime?)null : AsUtc(value.Value);
    }

    /// <summary>
    /// Scheduling helpers for task code.
    /// </summary>
    public static class TaskRunInfoExtensions
    {
        /// <summary>
        /// True when this is the first run of the task since <paramref name="sinceUtc"/> (see <see cref="TaskRunInfo.IsFirstRunSince"/>).
        /// Always true when <paramref name="executionInfo"/> is null, i.e. when the task code is called directly rather than by the task manager.
        /// </summary>
        public static bool IsFirstRunSince(this ITaskExecutionInfo executionInfo, DateTime sinceUtc)
        {
            if (executionInfo == null) return true;

            return executionInfo.Run.IsFirstRunSince(sinceUtc);
        }
    }
}
