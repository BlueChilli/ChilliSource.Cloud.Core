using ChilliSource.Cloud.Core.Distributed;
using ChilliSource.Cloud.Core.Tests.Infrastructure.TestModel;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ChilliSource.Cloud.Core.Tests.Data
{
    public class TaskRunInfoTests
    {
        static readonly DateTime Slot = new DateTime(2026, 12, 8, 6, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void IsFirstRunSince_RunStartedBeforeSlot_False()
        {
            var run = new TaskRunInfo(2, 1, Slot.AddMinutes(-2), Slot.AddMinutes(-62));

            Assert.False(run.IsFirstRunSince(Slot));
        }

        [Fact]
        public void IsFirstRunSince_FirstRunAfterSlot_True()
        {
            var run = new TaskRunInfo(2, 1, Slot.AddMinutes(76), Slot.AddMinutes(-2));

            Assert.True(run.IsFirstRunSince(Slot));
        }

        [Fact]
        public void IsFirstRunSince_RunStartedExactlyAtSlot_True()
        {
            var run = new TaskRunInfo(2, 1, Slot, Slot.AddMinutes(-60));

            Assert.True(run.IsFirstRunSince(Slot));
        }

        [Fact]
        public void IsFirstRunSince_PreviousRunAlreadyInSlot_False()
        {
            var run = new TaskRunInfo(3, 1, Slot.AddMinutes(65), Slot.AddMinutes(5));

            Assert.False(run.IsFirstRunSince(Slot));
        }

        [Fact]
        public void IsFirstRunSince_NoPreviousRun_True()
        {
            var run = new TaskRunInfo(1, 1, Slot.AddMinutes(5), (DateTime?)null);

            Assert.True(run.IsFirstRunSince(Slot));
        }

        [Fact]
        public void IsFirstRunSince_RunStartedBeforeSlot_DoesNotLoadPreviousRun()
        {
            var loads = 0;
            var run = new TaskRunInfo(2, 1, Slot.AddMinutes(-2), () => { loads++; return Slot.AddMinutes(-62); });

            run.IsFirstRunSince(Slot);

            Assert.Equal(0, loads);
        }

        [Fact]
        public void PreviousStartedAt_LoadedOnce()
        {
            var loads = 0;
            var run = new TaskRunInfo(2, 1, Slot.AddMinutes(5), () => { loads++; return Slot.AddMinutes(-55); });

            run.IsFirstRunSince(Slot);
            run.IsFirstRunSince(Slot.AddMinutes(1));
            var previous = run.PreviousStartedAt;

            Assert.Equal(1, loads);
        }

        [Fact]
        public void Times_AreUtc()
        {
            var run = new TaskRunInfo(2, 1, new DateTime(2026, 12, 8, 6, 5, 0, DateTimeKind.Unspecified), new DateTime(2026, 12, 8, 5, 5, 0, DateTimeKind.Unspecified));

            Assert.Equal(DateTimeKind.Utc, run.StartedAt.Kind);
            Assert.Equal(DateTimeKind.Utc, run.PreviousStartedAt.Value.Kind);
        }

        [Fact]
        public void IsFirstRunSince_NoExecutionInfo_True()
        {
            ITaskExecutionInfo executionInfo = null;

            Assert.True(executionInfo.IsFirstRunSince(Slot));
        }
    }

    [Trait("Category", "Database")]
    [Collection(DistributedTestsCollection.Name)]
    public class TaskRunInfoDistributedTests
    {
        public TaskRunInfoDistributedTests()
        {
            GlobalConfiguration.Instance.SetHostingEnvironment(new TestHostingEnvironmentModel());

            using (var context = TestDbContext.Create())
            {
                context.Database.EnsureCreated();

                context.Database.ExecuteSqlRaw("DELETE FROM SingleTasks");
                context.Database.ExecuteSqlRaw("DELETE FROM RecurrentTasks");
                context.Database.ExecuteSqlRaw("DELETE FROM DistributedLocks");
                context.SaveChanges();
            }
        }

        [Fact]
        public void RecurrentTask_EachRunSeesPreviousRunStart()
        {
            using (var manager = TaskManagerFactory.Create(() => TestDbContext.Create(), new TaskManagerOptions() { MainLoopWait = 100 }))
            {
                manager.RegisterTaskType(typeof(RecordRunTask), new TaskSettings("5B0B6C51-6F0E-4E43-9D52-2E7A8C1F3D11"));
                RecordRunTask.Clear();
                var recurrentId = manager.EnqueueRecurrentTask<RecordRunTask>(1000);

                var ticks = 0;
                manager.SubscribeToListener(() => { if (RecordRunTask.Count >= 3 || ticks++ > 300) manager.StopListener(); });
                TaskHelper.WaitSafeSync(() => manager.StartListener(delay: 100));
                manager.WaitTillListenerStops();

                Assert.True(manager.LatestListenerException == null);
                var runs = RecordRunTask.Runs;
                Assert.True(runs.Count >= 3, $"Expected at least 3 runs, got {runs.Count}");

                Assert.Null(runs[0].PreviousStartedAt);
                for (var i = 0; i < runs.Count; i++)
                {
                    Assert.Equal((int?)recurrentId, runs[i].RecurrentTaskId);
                    Assert.True(runs[i].FirstSinceOwnStart, $"Run {i} should be the first run since its own start");
                    if (i == 0) continue;

                    Assert.Equal((DateTime?)runs[i - 1].StartedAt, runs[i].PreviousStartedAt);
                    Assert.False(runs[i].FirstSincePreviousStart, $"Run {i} should not be the first run since the previous run's start");
                }

                using (var db = TestDbContext.Create())
                {
                    foreach (var run in runs)
                    {
                        var lastRunAt = db.SingleTasks.Where(t => t.Id == run.Id).Select(t => t.LastRunAt).Single();
                        Assert.Equal(lastRunAt, (DateTime?)run.StartedAt);
                    }
                }
            }
        }

        [Fact]
        public void SingleTask_HasNoPreviousRun()
        {
            using (var manager = TaskManagerFactory.Create(() => TestDbContext.Create(), new TaskManagerOptions() { MainLoopWait = 100 }))
            {
                manager.RegisterTaskType(typeof(RecordRunTask), new TaskSettings("5B0B6C51-6F0E-4E43-9D52-2E7A8C1F3D11"));
                RecordRunTask.Clear();
                var taskId = manager.EnqueueSingleTask<RecordRunTask>();

                var ticks = 0;
                manager.SubscribeToListener(() => { if (RecordRunTask.Count >= 1 || ticks++ > 100) manager.StopListener(); });
                TaskHelper.WaitSafeSync(() => manager.StartListener(delay: 100));
                manager.WaitTillListenerStops();

                var run = Assert.Single(RecordRunTask.Runs);
                Assert.Equal(taskId, run.Id);
                Assert.Null(run.RecurrentTaskId);
                Assert.Null(run.PreviousStartedAt);
                Assert.True(run.FirstSinceOwnStart);
            }
        }

        public class RecordedRun
        {
            public int Id { get; set; }
            public int? RecurrentTaskId { get; set; }
            public DateTime StartedAt { get; set; }
            public DateTime? PreviousStartedAt { get; set; }
            public bool FirstSinceOwnStart { get; set; }
            public bool? FirstSincePreviousStart { get; set; }
        }

        public class RecordRunTask : IDistributedTask<object>
        {
            private static readonly object _lock = new object();
            private static readonly List<RecordedRun> _runs = new List<RecordedRun>();

            public static void Clear() { lock (_lock) _runs.Clear(); }
            public static int Count { get { lock (_lock) return _runs.Count; } }
            public static List<RecordedRun> Runs { get { lock (_lock) return _runs.ToList(); } }

            public void Run(object parameter, ITaskExecutionInfo executionInfo)
            {
                var run = executionInfo.Run;
                var recorded = new RecordedRun
                {
                    Id = run.Id,
                    RecurrentTaskId = run.RecurrentTaskId,
                    StartedAt = run.StartedAt,
                    PreviousStartedAt = run.PreviousStartedAt,
                    FirstSinceOwnStart = executionInfo.IsFirstRunSince(run.StartedAt),
                    FirstSincePreviousStart = run.PreviousStartedAt == null ? (bool?)null : executionInfo.IsFirstRunSince(run.PreviousStartedAt.Value),
                };

                lock (_lock) _runs.Add(recorded);
            }
        }
    }
}
