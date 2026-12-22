namespace PhotoManager.Worker.Operations;

/// <summary>A Log Analytics query the agent runs: built from a fixed template, never written by a model.</summary>
/// <param name="Id">Stable name of the template (logs, tests and the development fake key on it).</param>
/// <param name="Kql">The query text.</param>
/// <param name="Window">How far back the query may look (the API's timespan; the query filters on its own too).</param>
public sealed record OpsQuery(string Id, string Kql, TimeSpan Window);
