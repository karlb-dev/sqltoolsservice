//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

#nullable disable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Microsoft.SqlTools.ServiceLayer.Profiler;
using Microsoft.SqlTools.ServiceLayer.Profiler.Contracts;
using NUnit.Framework;

namespace Microsoft.SqlTools.ServiceLayer.UnitTests.Profiler
{
    /// <summary>
    /// Tests for how ProfilerSessionMonitor delivers pushed events to viewers
    /// </summary>
    public class ProfilerSessionMonitorTests
    {
        private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(10);

        [Test]
        public void StartingTheSameSessionTwiceForAViewerDeliversEachEventOnce()
        {
            // The extension creates a session (profiler/createsession) and then starts it
            // (profiler/start) with the same owner URI, which registers the viewer twice.
            var monitor = new ProfilerSessionMonitor();
            var listener = new ThreadSafeSessionListener();
            monitor.AddSessionListener(listener);
            var created = new PushXEventSession("session_1");
            var started = new PushXEventSession("session_1");

            monitor.StartMonitoringSession("viewer", created);
            monitor.StartMonitoringSession("viewer", started);
            created.Push(CreateEvent());

            WaitForEvents(listener, "viewer", 1);
            Thread.Sleep(200);
            Assert.That(listener.EventCount("viewer"), Is.EqualTo(1), "Each event should reach the viewer once");
        }

        [Test]
        public void StartingAPausedViewerAgainResumesIt()
        {
            var monitor = new ProfilerSessionMonitor();
            var listener = new ThreadSafeSessionListener();
            monitor.AddSessionListener(listener);
            var session = new PushXEventSession("session_1");

            monitor.StartMonitoringSession("viewer", session);
            Assert.True(monitor.PauseViewer("viewer", out bool isPaused));
            Assert.True(isPaused);

            monitor.StartMonitoringSession("viewer", session);
            session.Push(CreateEvent());

            WaitForEvents(listener, "viewer", 1);
            Assert.That(listener.EventCount("viewer"), Is.EqualTo(1), "A restarted viewer should receive events");
        }

        [Test]
        public void ViewerThatStartsAnotherSessionGetsOnlyThatSessionsEventsAndStopsIt()
        {
            var monitor = new ProfilerSessionMonitor();
            var listener = new ThreadSafeSessionListener();
            monitor.AddSessionListener(listener);
            var first = new PushXEventSession("session_1");
            var second = new PushXEventSession("session_2");

            monitor.StartMonitoringSession("viewer", first);
            monitor.StartMonitoringSession("viewer", second);
            first.Push(CreateEvent("from_first"));
            second.Push(CreateEvent("from_second"));

            WaitForEvents(listener, "viewer", 1);
            Thread.Sleep(200);
            Assert.That(listener.EventNames("viewer"), Is.EqualTo(new[] { "from_second" }));

            Assert.True(monitor.StopMonitoringSession("viewer", out ProfilerSession stopped));
            Assert.That(stopped.XEventSession, Is.SameAs(second), "Stopping the viewer should stop the session it is watching now");
        }

        [Test]
        public void EventsPushedWhileTheMonitorFinishesABatchAreAllDelivered()
        {
            // Events arrive on the XELite thread while the monitor drains the buffer on another
            // thread. Run a number of bursts so the race windows are hit.
            const int rounds = 30;
            const int eventsPerRound = 5000;

            for (int round = 0; round < rounds; round++)
            {
                var monitor = new ProfilerSessionMonitor();
                var listener = new ThreadSafeSessionListener();
                monitor.AddSessionListener(listener);
                var session = new PushXEventSession($"session_{round}");
                monitor.StartMonitoringSession("viewer", session);

                var sent = new List<ProfilerEvent>(eventsPerRound);
                for (int i = 0; i < eventsPerRound; i++)
                {
                    var profilerEvent = CreateEvent();
                    sent.Add(profilerEvent);
                    session.Push(profilerEvent);
                    if (i % 7 == 0)
                    {
                        // Leave short gaps so the monitor keeps finding an empty buffer and exiting.
                        Thread.SpinWait(i % 3 == 0 ? 2000 : 50);
                    }
                }

                WaitForEvents(listener, "viewer", eventsPerRound);
                var received = listener.Events("viewer");
                Assert.That(received.Count, Is.EqualTo(eventsPerRound), $"Round {round}: every pushed event should be delivered");
                Assert.That(received.Select(e => e.UUID).Distinct().Count(), Is.EqualTo(eventsPerRound), $"Round {round}: no event should be delivered twice");
            }
        }

        [Test]
        public void LastEventIsDeliveredWhenItArrivesAsTheMonitorGoesIdle()
        {
            // After a burst, the monitor reads an empty buffer and goes idle. An event that arrives just
            // then must still be delivered, even if no later event comes along to wake the monitor.
            const int rounds = 3000;

            for (int round = 0; round < rounds; round++)
            {
                var monitor = new ProfilerSessionMonitor();
                var listener = new ThreadSafeSessionListener();
                monitor.AddSessionListener(listener);
                var session = new PushXEventSession($"session_{round}");
                monitor.StartMonitoringSession("viewer", session);

                session.Push(CreateEvent("first"));
                Thread.SpinWait(round % 300 * 10);
                session.Push(CreateEvent("last"));

                WaitForEvents(listener, "viewer", 2, TimeSpan.FromSeconds(2));
                Assert.That(listener.EventNames("viewer"), Is.EqualTo(new[] { "first", "last" }), $"Round {round}: the last event should not be left waiting");
            }
        }

        [Test]
        public void SessionThatEndsWhileTheMonitorFinishesABatchIsReportedStopped()
        {
            const int rounds = 200;

            for (int round = 0; round < rounds; round++)
            {
                var monitor = new ProfilerSessionMonitor();
                var listener = new ThreadSafeSessionListener();
                monitor.AddSessionListener(listener);
                var session = new PushXEventSession($"session_{round}");
                monitor.StartMonitoringSession("viewer", session);

                for (int i = 0; i < 50; i++)
                {
                    session.Push(CreateEvent());
                }
                Thread.SpinWait(round * 20);
                session.Complete();

                var stopwatch = Stopwatch.StartNew();
                while (listener.StoppedCount == 0 && stopwatch.Elapsed < DeliveryTimeout)
                {
                    Thread.Sleep(5);
                }

                Assert.That(listener.StoppedCount, Is.EqualTo(1), $"Round {round}: the viewer should be told the session stopped");
                Assert.That(listener.EventCount("viewer"), Is.EqualTo(50), $"Round {round}: events before the end should all be delivered");
            }
        }

        private static ProfilerEvent CreateEvent(string name = "sql_batch_completed")
        {
            return new ProfilerEvent(name, DateTimeOffset.UtcNow.ToString("o"), Guid.NewGuid());
        }

        private static void WaitForEvents(ThreadSafeSessionListener listener, string viewerId, int count, TimeSpan? timeout = null)
        {
            var stopwatch = Stopwatch.StartNew();
            while (listener.EventCount(viewerId) < count && stopwatch.Elapsed < (timeout ?? DeliveryTimeout))
            {
                Thread.Sleep(1);
            }
        }

        /// <summary>
        /// An observable XEvent session whose events the test pushes, like XELite does from its reader thread
        /// </summary>
        private sealed class PushXEventSession : IObservableXEventSession, IObservable<ProfilerEvent>
        {
            private readonly Lock observersLock = new();
            private readonly List<IObserver<ProfilerEvent>> observers = new List<IObserver<ProfilerEvent>>();

            public PushXEventSession(string id)
            {
                Id = new SessionId(id);
            }

            public SessionId Id { get; }

            public IObservable<ProfilerEvent> ObservableSessionEvents => this;

            public void Start() { }

            public void Stop() { }

            public IDisposable Subscribe(IObserver<ProfilerEvent> observer)
            {
                lock (observersLock)
                {
                    observers.Add(observer);
                }
                return new Unsubscriber(() =>
                {
                    lock (observersLock)
                    {
                        observers.Remove(observer);
                    }
                });
            }

            public void Push(ProfilerEvent profilerEvent)
            {
                foreach (var observer in Snapshot())
                {
                    observer.OnNext(profilerEvent);
                }
            }

            public void Complete()
            {
                foreach (var observer in Snapshot())
                {
                    observer.OnCompleted();
                }
            }

            private List<IObserver<ProfilerEvent>> Snapshot()
            {
                lock (observersLock)
                {
                    return observers.ToList();
                }
            }

            private sealed class Unsubscriber : IDisposable
            {
                private readonly Action onDispose;

                public Unsubscriber(Action onDispose)
                {
                    this.onDispose = onDispose;
                }

                public void Dispose() => onDispose();
            }
        }

        private sealed class ThreadSafeSessionListener : IProfilerSessionListener
        {
            private readonly Lock sync = new();
            private readonly Dictionary<string, List<ProfilerEvent>> events = new Dictionary<string, List<ProfilerEvent>>();
            private int stoppedCount;

            public int StoppedCount
            {
                get
                {
                    lock (sync)
                    {
                        return stoppedCount;
                    }
                }
            }

            public void EventsAvailable(string sessionId, List<ProfilerEvent> newEvents)
            {
                lock (sync)
                {
                    if (!events.TryGetValue(sessionId, out var list))
                    {
                        events[sessionId] = list = new List<ProfilerEvent>();
                    }
                    list.AddRange(newEvents);
                }
            }

            public void SessionStopped(string viewerId, SessionId sessionId, string errorMessage)
            {
                lock (sync)
                {
                    stoppedCount++;
                }
            }

            public int EventCount(string viewerId) => Events(viewerId).Count;

            public List<string> EventNames(string viewerId) => Events(viewerId).Select(e => e.Name).ToList();

            public List<ProfilerEvent> Events(string viewerId)
            {
                lock (sync)
                {
                    return events.TryGetValue(viewerId, out var list) ? list.ToList() : new List<ProfilerEvent>();
                }
            }
        }
    }
}
