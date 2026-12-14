using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Main-thread coroutine work, bounded concurrency; never runs Unity APIs on a worker.
// Explicit Dispose is used by UI cancellation because StopCoroutine need not
// dispose every nested iterator on all supported Unity versions.
public sealed class PrismCoroutineBatch : IDisposable
{
    sealed class Worker : IDisposable
    {
        readonly Stack<IEnumerator> stack = new();
        AsyncOperation waiting;
        public Worker(IEnumerator routine) => stack.Push(routine);
        public bool Step()
        {
            if (waiting != null && !waiting.isDone) return true;
            waiting = null;
            while (stack.Count > 0)
            {
                var routine = stack.Peek();
                if (!routine.MoveNext()) { (stack.Pop() as IDisposable)?.Dispose(); continue; }
                if (routine.Current is IEnumerator nested) { stack.Push(nested); continue; }
                if (routine.Current is AsyncOperation operation)
                {
                    if (operation.isDone) continue;
                    waiting = operation;
                }
                else if (routine.Current != null)
                    throw new NotSupportedException("Unexpected part-prefetch yield: " + routine.Current.GetType().Name);
                return true;
            }
            return false;
        }
        public void Dispose() { while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose(); }
    }

    readonly Queue<IEnumerator> pending;
    readonly List<Worker> active = new();
    readonly int concurrency;
    readonly Action<int> onCompleted;
    bool disposed;
    int cursor;
    public int Completed { get; private set; }
    public Exception Error { get; private set; }

    public PrismCoroutineBatch(IEnumerable<IEnumerator> routines, int concurrency = 2, Action<int> onCompleted = null)
    {
        pending = new Queue<IEnumerator>(routines);
        this.concurrency = Math.Max(1, concurrency); this.onCompleted = onCompleted;
    }

    public IEnumerator Run()
    {
        while (!disposed && (pending.Count > 0 || active.Count > 0))
        {
            while (active.Count < concurrency && pending.Count > 0) active.Add(new Worker(pending.Dequeue()));
            var budget = System.Diagnostics.Stopwatch.StartNew();
            for (var remaining = active.Count; remaining > 0 && active.Count > 0; remaining--)
            {
                if (cursor >= active.Count) cursor = 0;
                try
                {
                    if (!active[cursor].Step())
                    {
                        active[cursor].Dispose(); active.RemoveAt(cursor); Completed++; onCompleted?.Invoke(Completed);
                    }
                    else cursor++;
                }
                catch (Exception ex) { Error = ex; Dispose(); break; }
                if (budget.ElapsedMilliseconds >= 6) break;
            }
            if (!disposed && (pending.Count > 0 || active.Count > 0)) yield return null;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var worker in active) worker.Dispose();
        active.Clear();
        while (pending.Count > 0) (pending.Dequeue() as IDisposable)?.Dispose();
    }
}
