# Run a pipeline

Use `Blueprint.Pipelines` to run a sequence of operations on a context supplied by your application. Each operation derives from `BlueprintPipelineStep<T>` and implements `void Run(T context)`. The pipeline runs each step synchronously in registration order.

## Register and run steps

This .NET 10 console example trims product names before sorting them. Both steps receive the same list, so the second step sees the first step's edits.

```csharp
using System;
using System.Collections.Generic;
using Blueprint.Pipelines;

BlueprintPipeline<List<string>> pipeline = new BlueprintPipeline<List<string>>();
pipeline.AddStep(new TrimNamesStep());
pipeline.AddStep(new SortNamesStep());

List<string> names = new List<string> { " pear ", "apple" };
pipeline.Run(names);
Console.WriteLine(string.Join(", ", names));

public sealed class TrimNamesStep : BlueprintPipelineStep<List<string>>
{
    /// <inheritdoc/>
    public override void Run(List<string> context)
    {
        for (int index = 0; index < context.Count; index++)
        {
            context[index] = context[index].Trim();
        }
    }
}

public sealed class SortNamesStep : BlueprintPipelineStep<List<string>>
{
    /// <inheritdoc/>
    public override void Run(List<string> context)
    {
        context.Sort(StringComparer.Ordinal);
    }
}
```

The example prints `apple, pear`. Use a reference type for `T` when steps need to share changes. A value type is passed by value.

Call `AddStep` before or between runs. If a run is in progress, `AddStep` waits for an exclusive write lock until all runs finish, including runs that fail or are canceled. The new step runs on subsequent calls to `Run`. A null step or context throws `ArgumentNullException`.

## Handle step failures

By default, `Run` stops and propagates the first exception. To handle a failure, pass a `continueOnError` callback to the constructor. The callback receives the failed step and its exception. It can log the error and decide whether the next step can safely run.

- Return `true` to continue with the next step. Changes already made to the context remain in place.
- Return `false` to rethrow the original exception.
- If the callback throws, its exception ends the run.
- An `OperationCanceledException` always ends the run without invoking the callback.

## Concurrent runs

A step or its error handler cannot call `AddStep` on the same running pipeline. This would wait for its own execution to finish, so `AddStep` throws `InvalidOperationException`. Register new steps after the run returns.

`Run` holds a read lock for the entire sequence. Different calls to `Run` can overlap. They share the registered step instances and error handler. Keep request-specific data in a separate context for each run and use local variables inside the steps.

## Related topics

- [BlueprintPipeline source](../../Visual%20Studio%20Project/Blueprint/Pipelines/BlueprintPipeline.cs)
- [BlueprintPipelineStep source](../../Visual%20Studio%20Project/Blueprint/Pipelines/BlueprintPipelineStep.cs)
- [Pipelines index](Pipelines.md)
