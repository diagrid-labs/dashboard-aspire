using Dapr.Actors;
using Dapr.Actors.Client;
using Dapr.Actors.Runtime;
using Dapr.Workflow;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddActors(options => options.Actors.RegisterActor<CounterActor>());
builder.Services.AddDaprWorkflow(options =>
{
    options.RegisterWorkflow<GreetingWorkflow>();
    options.RegisterActivity<GreetActivity>();
});

var app = builder.Build();

app.MapActorsHandlers();

app.MapGet("/", () => "Dapr app for the Dapr Dev Dashboard sample");

// Increments the counter actor with the given id and returns the new value.
app.MapPost("/counter/{id}", async (string id) =>
{
    var proxy = ActorProxy.Create<ICounterActor>(new ActorId(id), nameof(CounterActor));
    return Results.Ok(new { id, count = await proxy.IncrementAsync() });
});

// Schedules the greeting workflow.
app.MapPost("/greet/{name}", async (string name, DaprWorkflowClient client) =>
{
    var instanceId = await client.ScheduleNewWorkflowAsync(nameof(GreetingWorkflow), input: name);
    return Results.Accepted($"/greet/{instanceId}", new { instanceId });
});

app.Run();

public interface ICounterActor : IActor
{
    Task<int> IncrementAsync();
}

public class CounterActor(ActorHost host) : Actor(host), ICounterActor
{
    public async Task<int> IncrementAsync()
    {
        var current = await StateManager.TryGetStateAsync<int>("count");
        var next = (current.HasValue ? current.Value : 0) + 1;
        await StateManager.SetStateAsync("count", next);
        return next;
    }
}

public class GreetingWorkflow : Workflow<string, string>
{
    public override Task<string> RunAsync(WorkflowContext context, string name) =>
        context.CallActivityAsync<string>(nameof(GreetActivity), name);
}

public class GreetActivity : WorkflowActivity<string, string>
{
    public override Task<string> RunAsync(WorkflowActivityContext context, string name) =>
        Task.FromResult($"Hello, {name}!");
}
