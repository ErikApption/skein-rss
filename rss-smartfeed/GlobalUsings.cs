global using System.Collections.Immutable;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Localization;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Options;
global using RssSmartfeed.Client;
global using RssSmartfeed.DataContracts;
global using RssSmartfeed.DataContracts.Serialization;
global using RssSmartfeed.Models;
global using RssSmartfeed.Presentation;
global using RssSmartfeed.Services.Caching;
global using RssSmartfeed.Services.Endpoints;
global using RssSmartfeed.Services.Feeds;
global using Uno.Extensions.Http.Kiota;
global using ApplicationExecutionState = Windows.ApplicationModel.Activation.ApplicationExecutionState;
[assembly: Uno.Extensions.Reactive.Config.BindableGenerationTool(3)]
