using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace UnityMcp.Editor
{
    /// <summary>Marshals work from HTTP worker threads onto the Unity main thread.</summary>
    public static class MainThreadDispatcher
    {
        private sealed class WorkItem
        {
            public Func<object> Func;
            public TaskCompletionSource<object> Completion;
        }

        private static readonly ConcurrentQueue<WorkItem> Queue = new ConcurrentQueue<WorkItem>();
        private static int _mainThreadId = -1;
        private static bool _hooked;
        private static int _shuttingDown;
        private static int _generation;

        public static void Initialize()
        {
            if (_mainThreadId == -1)
            {
                _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            }
            Interlocked.Exchange(ref _shuttingDown, 0);
            if (!_hooked)
            {
                EditorApplication.update -= Pump;
                EditorApplication.update += Pump;
                _hooked = true;
            }
        }

        public static bool IsMainThread
        {
            get { return _mainThreadId != -1 && Thread.CurrentThread.ManagedThreadId == _mainThreadId; }
        }

        public static bool IsShuttingDown
        {
            get { return Volatile.Read(ref _shuttingDown) != 0; }
        }

        internal static int PendingCount
        {
            get { return Queue.Count; }
        }

        public static T RunOnMainThread<T>(Func<T> func, int timeoutMs, CancellationToken cancellationToken)
        {
            if (IsMainThread)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Operation cancelled.", cancellationToken);
                }
                return func();
            }

            if (IsShuttingDown)
            {
                throw new OperationCanceledException("Unity Editor is reloading or shutting down; main-thread work was rejected.");
            }
            if (_mainThreadId == -1)
            {
                throw new InvalidOperationException("MainThreadDispatcher is not initialized.");
            }
            int generation = Volatile.Read(ref _generation);
            var item = new WorkItem
            {
                Func = delegate { return (object)func(); },
                Completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously)
            };

            CancellationTokenRegistration registration = default(CancellationTokenRegistration);
            if (cancellationToken.CanBeCanceled)
            {
                registration = cancellationToken.Register(delegate
                {
                    item.Completion.TrySetCanceled();
                });
            }

            Queue.Enqueue(item);
            // Shutdown may have drained the queue between the check above and the enqueue.
            if (IsShuttingDown || Volatile.Read(ref _generation) != generation)
            {
                item.Completion.TrySetCanceled();
            }
            try
            {
                bool completed;
                try
                {
                    completed = item.Completion.Task.Wait(timeoutMs, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    item.Completion.TrySetCanceled();
                    throw;
                }
                if (!completed)
                {
                    item.Completion.TrySetCanceled();
                    throw new TimeoutException("Main thread execution timed out after " + timeoutMs + " ms.");
                }
                object result = item.Completion.Task.GetAwaiter().GetResult();
                if (result is T)
                {
                    return (T)result;
                }
                return default(T);
            }
            finally
            {
                registration.Dispose();
            }
        }

        public static void Pump()
        {
            WorkItem item;
            while (Queue.TryDequeue(out item))
            {
                if (item.Completion.Task.IsCompleted)
                {
                    continue;
                }
                try
                {
                    object result = item.Func();
                    item.Completion.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    item.Completion.TrySetException(ex);
                }
            }
        }

        /// <summary>Stops pumping, cancels queued and pending main-thread work. Safe to call from reload/quit hooks.</summary>
        public static void Shutdown()
        {
            Interlocked.Increment(ref _generation);
            Interlocked.Exchange(ref _shuttingDown, 1);
            if (_hooked)
            {
                EditorApplication.update -= Pump;
                _hooked = false;
            }
            WorkItem item;
            while (Queue.TryDequeue(out item))
            {
                item.Completion.TrySetCanceled();
            }
            _mainThreadId = -1;
        }
    }
}
