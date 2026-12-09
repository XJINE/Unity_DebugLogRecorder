# Unity_DebugLogRecorder

Replaces the default Debug.unityLogger.logHandler and records log history per class and per instance.

## Importing

You can use Package Manager or import it directly.

```
https://github.com/XJINE/Unity_DebugLogRecorder.git?path=Assets/Packages/DebugLogRecorders
```

## How To Use

Just call `Debug.Log()` as usual.
Then get the history with `DebugLogRecorder.GetHistory<T>()`.

### Per instance

Logs with `context` are also recorded per instance.

```csharp
Debug.Log("message", this);

var history = DebugLogRecorder.GetHistory(this);
```

- `GetHistory(instanceId)` is available when the instance is no longer referenced.
- `GetInstanceIds()` and `GetAllInstanceHistory()` enumerate the recorded instances.
- Only the `MaxInstances` most recently logged instances are kept (256 by default).
  History of a destroyed instance stays until it is pushed out.

### Recommends

- https://github.com/XJINE/Unity_DebugLogContextWeaver

DebugLogContextWeaver adds `context` to your `Debug.Log()` calls automatically,
so each entry also records the instance name and ID,
and every log is recorded per instance without writing `context` by hand.