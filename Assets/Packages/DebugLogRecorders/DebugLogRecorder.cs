using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;
#if UNITY_EDITOR
using UnityEditor;
#endif

// NOTE:
// GetInstanceID() is obsolete since Unity 6.4 and a compile error since 6.5.
// GetEntityId() is available from Unity 6.3 (6000.3).

#if UNITY_6000_3_OR_NEWER
using InstanceId = UnityEngine.EntityId;
#else
using InstanceId = System.Int32;
#endif

namespace DebugLogRecorders {
public class DebugLogRecorder : ILogHandler
{
    // CAUTION:
    // Some string-based APIs are required because classes may be generated dynamically.

    private const int DefaultMaxHistoryPerClass    = 50;
    private const int DefaultMaxHistoryPerInstance = 50;
    private const int DefaultMaxInstances          = 256;

    private static int _maxHistoryPerClass    = DefaultMaxHistoryPerClass;
    private static int _maxHistoryPerInstance = DefaultMaxHistoryPerInstance;
    private static int _maxInstances          = DefaultMaxInstances;

    public static int MaxHistoryPerClass
    {
        get => _maxHistoryPerClass;
        set
        {
            lock (Lock)
            {
                _maxHistoryPerClass = Math.Max(1, value);

                foreach (var queue in HistoryByClass.Values)
                {
                    Trim(queue, _maxHistoryPerClass);
                }
            }
        }
    }

    public static int MaxHistoryPerInstance
    {
        get => _maxHistoryPerInstance;
        set
        {
            lock (Lock)
            {
                _maxHistoryPerInstance = Math.Max(1, value);

                foreach (var history in InstanceOrder)
                {
                    Trim(history.Entries, _maxHistoryPerInstance);
                }
            }
        }
    }

    public static int MaxInstances
    {
        get => _maxInstances;
        set
        {
            lock (Lock)
            {
                _maxInstances = Math.Max(1, value);

                while (_maxInstances < InstanceOrder.Count)
                {
                    HistoryByInstance.Remove(InstanceOrder.Last.Value.Id);
                    InstanceOrder.RemoveLast();
                }
            }
        }
    }

    public struct LogEntry
    {
        public DateTime    Timestamp;
        public LogType     LogType;
        public InstanceId? InstanceId;
        public string      InstanceName;
        public string      Message;
    }

    private sealed class InstanceHistory
    {
        public          InstanceId      Id;
        public          string          ClassName;
        public readonly Queue<LogEntry> Entries = new();
    }

    private static readonly object                                                  Lock              = new();
    private static readonly Dictionary<string, Queue<LogEntry>>                     HistoryByClass    = new();
    private static readonly Dictionary<InstanceId, LinkedListNode<InstanceHistory>> HistoryByInstance = new();
    private static readonly LinkedList<InstanceHistory>                             InstanceOrder     = new();

    private static ILogHandler _defaultLogHandler;

    #if UNITY_EDITOR
    [InitializeOnLoadMethod]
    #endif
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Setup()
    {
        if (Debug.unityLogger.logHandler is not DebugLogRecorder)
        {
            _defaultLogHandler = Debug.unityLogger.logHandler;
            Debug.unityLogger.logHandler = new DebugLogRecorder();
        }
    }

    // NOTE:
    // "HideInCallstack" is required so that double-clicking a log in the Editor Console
    // jumps to where the log was actually emitted.

    [HideInCallstack]
    public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
    {
        var message = format == "{0}" && args is { Length: 1 } && args[0] is string s
                    ? s
                    : string.Format(format, args);

        Record(logType, context, message);

        _defaultLogHandler.LogFormat(logType, context, format, args); // Output to default editor console.
    }

    [HideInCallstack]
    public void LogException(Exception exception, UnityEngine.Object context)
    {
        Record(LogType.Exception, context, exception.ToString());
        _defaultLogHandler.LogException(exception, context);
    }

    [HideInCallstack]
    private static void Record(LogType logType, UnityEngine.Object context, string message)
    {
        string      className;
        InstanceId? instanceId   = null;
        string      instanceName = null;

        // NOTE:
        // When called like Debug.Log(message:msg, context:this)
        if (context != null)
        {
            className    = context.GetType().Name;
            instanceId   = GetInstanceId(context);
            instanceName = context.name;
        }
        // NOTE:
        // When called like Debug.Log(message:msg)
        else
        {
            className = FindCallerClassName();
        }

        var entry = new LogEntry
        {
            Timestamp    = DateTime.Now,
            LogType      = logType,
            InstanceId   = instanceId,
            InstanceName = instanceName,
            Message      = message
        };

        lock (Lock)
        {
            var queue = GetOrCreateQueue(className);

            Enqueue(queue, entry, _maxHistoryPerClass);

            if (instanceId.HasValue)
            {
                Enqueue(GetOrAddInstanceQueue(instanceId.Value, className), entry, _maxHistoryPerInstance);
            }
        }
    }

    private static InstanceId GetInstanceId(UnityEngine.Object instance)
    {
        #if UNITY_6000_3_OR_NEWER
        return instance.GetEntityId();
        #else
        return instance.GetInstanceID();
        #endif
    }

    private static Queue<LogEntry> GetOrAddInstanceQueue(InstanceId instanceId, string className)
    {
        // CAUTION:
        // Must be called inside lock.

        if (HistoryByInstance.TryGetValue(instanceId, out var node))
        {
            if (node != InstanceOrder.First)
            {
                InstanceOrder.Remove(node);
                InstanceOrder.AddFirst(node);
            }

            return node.Value.Entries;
        }

        if (_maxInstances <= InstanceOrder.Count)
        {
            // NOTE:
            // Reuses the least recently logged one to avoid allocation.

            node = InstanceOrder.Last;

            InstanceOrder.RemoveLast();
            HistoryByInstance.Remove(node.Value.Id);

            node.Value.Entries.Clear();
        }
        else
        {
            node = new LinkedListNode<InstanceHistory>(new InstanceHistory());
        }

        node.Value.Id        = instanceId;
        node.Value.ClassName = className;

        InstanceOrder.AddFirst(node);
        HistoryByInstance[instanceId] = node;

        return node.Value.Entries;
    }

    private static void Enqueue(Queue<LogEntry> queue, in LogEntry entry, int maxCount)
    {
        Trim(queue, maxCount - 1);
        queue.Enqueue(entry);
    }

    private static void Trim(Queue<LogEntry> queue, int maxCount)
    {
        while (maxCount < queue.Count)
        {
            queue.Dequeue();
        }
    }

    private static Queue<LogEntry> GetOrCreateQueue(string className)
    {
        // CAUTION:
        // Must be called inside lock.

        if (!HistoryByClass.TryGetValue(className, out var queue))
        {
            queue = new Queue<LogEntry>(_maxHistoryPerClass);
            HistoryByClass[className] = queue;
        }

        return queue;
    }

    private static string FindCallerClassName()
    {
        // NOTE:
        // Walks up the stack and returns the first frame outside the logging pipeline.
        // The stack from here is:
        // Record -> LogFormat/LogException -> UnityEngine.Logger.* -> UnityEngine.Debug.* -> caller,
        // but a fixed skip count is fragile (overload depth, JIT inlining), so skip by type instead.

        const int maxFramesToInspect = 16;

        var loggerType = Debug.unityLogger?.GetType();

        for (var i = 1; i < maxFramesToInspect; i++)
        {
            var method = new StackFrame(skipFrames:i, fNeedFileInfo:false).GetMethod();
            if (method == null)
            {
                break; // Reached the end of the stack.
            }

            var type = method.DeclaringType;
            if (type == null
             || type == typeof(DebugLogRecorder)
             || type == typeof(Debug)
             || type == typeof(Logger)
             || type == loggerType)
            {
                continue;
            }

            return type.Name;
        }

        return "UnknownClass";
    }

    public static void Register<T>() => Register(typeof(T).Name);

    public static void Register(string className)
    {
        lock (Lock)
        {
            GetOrCreateQueue(className);
        }
    }

    public static bool Unregister<T>() => Unregister(typeof(T).Name);

    public static bool Unregister(string className)
    {
        // NOTE:
        // Also removes the history of instances of the class,
        // so that no logs of an unregistered class remain.

        if (className == null)
        {
            return false;
        }

        lock (Lock)
        {
            var removed = HistoryByClass.Remove(className);

            var node = InstanceOrder.First;
            while (node != null)
            {
                var next = node.Next;

                if (node.Value.ClassName == className)
                {
                    InstanceOrder.Remove(node);
                    HistoryByInstance.Remove(node.Value.Id);
                    removed = true;
                }

                node = next;
            }

            return removed;
        }
    }

    public static IReadOnlyCollection<LogEntry> GetHistory<T>() => GetHistory(typeof(T).Name);

    public static IReadOnlyCollection<LogEntry> GetHistory(string className)
    {
        // CAUTION:
        // Returning an empty array is the correct behavior.
        // A class may have no logs yet, but it may log later.
        // A debug feature should throw as few exceptions as possible.

        if (className == null)
        {
            return Array.Empty<LogEntry>();
        }

        lock (Lock)
        {
            return HistoryByClass.TryGetValue(className, out var queue)
                  ? queue.ToArray() // To prevent InvalidOperationException caused by Debug.Log in another thread.
                  : Array.Empty<LogEntry>();
        }
    }

    public static IReadOnlyCollection<string> GetClassNames()
    {
        lock (Lock)
        {
            return 0 < HistoryByClass.Count ? new List<string>(HistoryByClass.Keys)
                                            : Array.Empty<string>();
        }
    }

    public static IReadOnlyDictionary<string, IReadOnlyCollection<LogEntry>> GetAllHistory()
    {
        lock (Lock)
        {
            var snapshot = new Dictionary<string, IReadOnlyCollection<LogEntry>>(HistoryByClass.Count);

            foreach (var (className, queue) in HistoryByClass)
            {
                snapshot[className] = queue.ToArray();
            }

            return snapshot;
        }
    }

    // NOTE:
    // Only logs with context are recorded per instance.
    // The instance is the context itself.
    // So Debug.Log(msg, gameObject) is recorded under the GameObject, not under the component.

    public static IReadOnlyCollection<LogEntry> GetHistory(UnityEngine.Object instance)
    {
        // NOTE:
        // "is null" is used instead of "== null" so that
        // the history of a destroyed instance is still available.

        return instance is null ? Array.Empty<LogEntry>()
                                : GetHistory(GetInstanceId(instance));
    }

    public static IReadOnlyCollection<LogEntry> GetHistory(InstanceId instanceId)
    {
        lock (Lock)
        {
            return HistoryByInstance.TryGetValue(instanceId, out var node)
                  ? node.Value.Entries.ToArray()
                  : Array.Empty<LogEntry>();
        }
    }

    public static IReadOnlyCollection<InstanceId> GetInstanceIds()
    {
        lock (Lock)
        {
            if (InstanceOrder.Count == 0)
            {
                return Array.Empty<InstanceId>();
            }

            var instanceIds = new List<InstanceId>(InstanceOrder.Count);

            foreach (var history in InstanceOrder)
            {
                instanceIds.Add(history.Id);
            }

            return instanceIds;
        }
    }

    public static IReadOnlyCollection<InstanceId> GetInstanceIds<T>() => GetInstanceIds(typeof(T).Name);

    public static IReadOnlyCollection<InstanceId> GetInstanceIds(string className)
    {
        if (className == null)
        {
            return Array.Empty<InstanceId>();
        }

        lock (Lock)
        {
            List<InstanceId> instanceIds = null;

            foreach (var history in InstanceOrder)
            {
                if (history.ClassName == className)
                {
                    (instanceIds ??= new List<InstanceId>()).Add(history.Id);
                }
            }

            return instanceIds ?? (IReadOnlyCollection<InstanceId>)Array.Empty<InstanceId>();
        }
    }

    public static IReadOnlyDictionary<InstanceId, IReadOnlyCollection<LogEntry>> GetAllInstanceHistory()
    {
        lock (Lock)
        {
            var snapshot = new Dictionary<InstanceId, IReadOnlyCollection<LogEntry>>(InstanceOrder.Count);

            foreach (var history in InstanceOrder)
            {
                snapshot[history.Id] = history.Entries.ToArray();
            }

            return snapshot;
        }
    }

    [HideInCallstack]
    public static void LogWithoutRecording(string message, UnityEngine.Object context = null, LogType logType = LogType.Log)
    {
        // NOTE:
        // Writes to the original log handler without recording to history.

        var handler = _defaultLogHandler ?? Debug.unityLogger.logHandler;
            handler.LogFormat(logType, context, "{0}", message);
    }

    [HideInCallstack]
    public static void RecordWithoutLogging(string message, UnityEngine.Object context = null, LogType logType = LogType.Log)
    {
        // NOTE:
        // Records to history without writing to the console.
        // Counterpart of LogWithoutRecording.

        Record(logType, context, message);
    }
}}