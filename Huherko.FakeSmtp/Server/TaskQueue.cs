using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Huherko.FakeSmtp.Server
{
    public interface ITaskQueue
    {
        Task QueueTask(Action action, bool priority);
        void Start();
    }

    public class TaskQueue : ITaskQueue
    {
        private readonly ILogger<TaskQueue> logger;
        private BlockingCollection<Action> processingQueue = new BlockingCollection<Action>();

        private BlockingCollection<Action> priorityProcessingQueue = new BlockingCollection<Action>();

        public TaskQueue(ILogger<TaskQueue> logger)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task QueueTask(Action action, bool priority)
        {
            // S11-009: without this option the awaiting code (SMTP session, HTTP request) would run on the single queue thread and
            // block every other queued operation.
            TaskCompletionSource<object> tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);

            Action wrapper = () =>
            {
                try
                {
                    action();
                    tcs.SetResult(null);
                }
                catch (Exception e)
                {
                    logger.LogError(e, "TaskQueue action threw an unhandled exception");
                    tcs.SetException(e);
                }
            };


            if (priority)
            {
                priorityProcessingQueue.Add(wrapper);
            }
            else
            {
                processingQueue.Add(wrapper);
            }

            return tcs.Task;
        }

        private Task ProcessingTaskWork()
        {
            while (!processingQueue.IsCompleted && !priorityProcessingQueue.IsCompleted)
            {
                Action nextItem;
                try
                {
                    BlockingCollection<Action>.TakeFromAny(new[] {priorityProcessingQueue, processingQueue}, out nextItem);
                }
                catch (InvalidOperationException)
                {
                    if (processingQueue.IsCompleted || priorityProcessingQueue.IsCompleted)
                    {
                        break;
                    }

                    throw;
                }

                nextItem();
            }

            return Task.CompletedTask;
        }

        public void Start()
        {
            Task.Run(ProcessingTaskWork);
        }
    }
}