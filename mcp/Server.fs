module Mcp.Server

// The local Streamable HTTP MCP endpoint (spec 108). Transport handlers live here and only submit
// requests to `Mcp.Service`; game state is never read or mutated on a transport thread. Kestrel binds
// loopback only and the endpoint is mapped at `/mcp`.

open System
open System.Collections.Generic
open System.Net
open System.Text.Json
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Logging
open ModelContextProtocol.Server
open ModelContextProtocol.Protocol
open Mcp.Wire
open Mcp.Tools
open Mcp.Service

let defaultPort = 7317

/// A running MCP host; `stop` releases Kestrel and its background resources.
type Host =
    { App : WebApplication
      Port : int }

/// Parse `--mcp` (default port) and `--mcp=<port>` from the launch arguments. No flag means `Ok None`.
let parseArgs (args: string array) : Result<int option, string> =
    let mutable result = Ok None
    for arg in args do
        if arg = "--mcp" then
            result <- Ok (Some defaultPort)
        elif arg.StartsWith("--mcp=", StringComparison.Ordinal) then
            let text = arg.Substring 6
            match Int32.TryParse text with
            | true, port when port >= 1 && port <= 65535 -> result <- Ok (Some port)
            | _ -> result <- Error (sprintf "invalid --mcp port '%s'" text)
    result

let private toolResult (outcome: Outcome) : CallToolResult =
    let block = TextContentBlock(Text = outcome.Json)
    let result = CallToolResult()
    result.Content <- ResizeArray<ContentBlock>([ block :> ContentBlock ]) :> IList<ContentBlock>
    result.IsError <- Nullable<bool>(outcome.IsError)
    result

let private listToolsResult () : ListToolsResult =
    let tools = ResizeArray<ModelContextProtocol.Protocol.Tool>()
    for def in (Mcp.Tools.tools : ToolDef list) do
        let tool = ModelContextProtocol.Protocol.Tool(Name = def.Name)
        tool.Description <- def.Description
        use doc = JsonDocument.Parse def.InputSchema
        tool.InputSchema <- doc.RootElement.Clone()
        tools.Add tool
    let result = ListToolsResult()
    result.Tools <- tools :> IList<ModelContextProtocol.Protocol.Tool>
    result

let private listResourcesResult () : ListResourcesResult =
    let resources = ResizeArray<ModelContextProtocol.Protocol.Resource>()
    for def in (Mcp.Tools.resources : ResourceDef list) do
        let resource = ModelContextProtocol.Protocol.Resource(Name = def.Name, Uri = def.Uri)
        resource.Description <- def.Description
        resource.MimeType <- def.MimeType
        resources.Add resource
    let result = ListResourcesResult()
    result.Resources <- resources :> IList<ModelContextProtocol.Protocol.Resource>
    result

let private callTool (service: Service) (name: string) (arguments: IDictionary<string, JsonElement>) : Task<CallToolResult> =
    task {
        let args =
            match arguments with
            | null -> "{}"
            | values ->
                let o = JsonObject()
                for pair in values do o.[pair.Key] <- JsonNode.Parse(pair.Value.GetRawText())
                o.ToJsonString()
        let! outcome = Mcp.Service.submit service { Kind = RequestKind.ToolRequest; Name = name; Arguments = args }
        return toolResult outcome
    }

let private readResource (service: Service) (uri: string) : Task<ReadResourceResult> =
    task {
        let! outcome = Mcp.Service.submit service { Kind = RequestKind.ResourceRequest; Name = uri; Arguments = "{}" }
        let mime =
            if outcome.IsError then "application/json"
            else
                Mcp.Tools.resources
                |> List.tryFind (fun r -> r.Uri = uri)
                |> Option.map (fun r -> r.MimeType)
                |> Option.defaultValue "text/plain"
        let contents = TextResourceContents(Text = outcome.Json, Uri = uri)
        contents.MimeType <- mime
        let result = ReadResourceResult()
        result.Contents <- ResizeArray<ResourceContents>([ contents :> ResourceContents ]) :> IList<ResourceContents>
        return result
    }

/// Start the local endpoint. A bind/start failure is reported and returns `None`; the game continues.
let start (service: Service) (port: int) : Host option =
    try
        let builder = WebApplication.CreateBuilder()
        builder.Logging.ClearProviders() |> ignore
        builder.WebHost.ConfigureKestrel(fun options -> options.Listen(IPAddress.Loopback, port)) |> ignore

        let listTools = McpRequestHandler<ListToolsRequestParams, ListToolsResult>(fun _ _ -> ValueTask<ListToolsResult>(listToolsResult ()))
        let callToolHandler = McpRequestHandler<CallToolRequestParams, CallToolResult>(fun context _ -> ValueTask<CallToolResult>(callTool service context.Params.Name context.Params.Arguments))
        let listResources = McpRequestHandler<ListResourcesRequestParams, ListResourcesResult>(fun _ _ -> ValueTask<ListResourcesResult>(listResourcesResult ()))
        let readResourceHandler = McpRequestHandler<ReadResourceRequestParams, ReadResourceResult>(fun context _ -> ValueTask<ReadResourceResult>(readResource service context.Params.Uri))

        builder.Services
            .AddMcpServer(fun options -> options.ServerInfo <- Implementation(Name = "sugoi", Version = "1.0.0"))
            .WithHttpTransport()
            .WithListToolsHandler(listTools)
            .WithCallToolHandler(callToolHandler)
            .WithListResourcesHandler(listResources)
            .WithReadResourceHandler(readResourceHandler)
        |> ignore

        let app = builder.Build()
        app.MapMcp("/mcp") |> ignore
        app.StartAsync().GetAwaiter().GetResult()
        do printfn "MCP: listening on http://127.0.0.1:%d/mcp" port
        Some { App = app; Port = port }
    with ex ->
        do Diagnostics.reportf "mcp: could not listen on 127.0.0.1:%d (%s); server disabled" port ex.Message
        None

let stop (host: Host) : unit =
    try host.App.StopAsync().GetAwaiter().GetResult() with ex -> Diagnostics.reportf "mcp: stop failed: %s" ex.Message
    try (host.App :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult() with _ -> ()
