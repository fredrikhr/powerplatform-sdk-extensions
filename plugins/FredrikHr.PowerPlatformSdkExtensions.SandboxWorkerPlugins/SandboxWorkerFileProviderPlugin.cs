using System.Reflection;

using FredrikHr.PowerPlatformSdkExtensions.PluginRuntime;

using static FredrikHr.PowerPlatformSdkExtensions.SandboxWorkerPlugins.SandboxWorkerPluginHelpers;

namespace FredrikHr.PowerPlatformSdkExtensions.SandboxWorkerPlugins;

public class SandboxWorkerFileProviderPlugin() : PluginBase(), IPlugin
{
    private static class InputParameterNames
    {
        public const string FilePath = nameof(FilePath);
        public const string InformationOnly = nameof(InformationOnly);
    }

    private static class OutputParameterNames
    {
        public const string ContentBase64 = nameof(ContentBase64);
        public const string FileInfo = nameof(FileInfo);
        public const string Uri = nameof(Uri);
        public const string AssemblyName = nameof(System.Reflection.AssemblyName);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031: Do not catch general exception types",
        Justification = nameof(ITracingService)
        )]
    protected override void ExecuteCore(IServiceProvider serviceProvider, PluginExecutionInformation info)
    {
        if (serviceProvider is null) return;
        var pluginCtx = serviceProvider.Get<IPluginExecutionContext>() ??
            throw new InvalidPluginExecutionException(
                OperationStatus.Failed,
                $"${nameof(IPluginExecutionContext)} is null."
                );

        var trace = serviceProvider.Get<ITracingService>();
        var logger = serviceProvider.Get<ILogger>();
        var paramsIn = pluginCtx.InputParameters;
        var paramsOut = pluginCtx.OutputParameters;

        if (!paramsIn.TryGetValue(InputParameterNames.FilePath, out string filePath))
            throw new InvalidPluginExecutionException(
                $"Missing input parameter: {InputParameterNames.FilePath}",
                PluginHttpStatusCode.BadRequest
                );
        if (pluginCtx.InputParameterOrDefault<bool>(InputParameterNames.InformationOnly) == false)
        {
            void ExceptionLogger(Exception exception, LogLevel logLevel)
            {
                logger?.Log(logLevel, exception, LogExceptionFormat, exception);
                trace?.Trace(TraceExceptionFormat, exception);
            }

            byte[] fileBytes = ReadFileBytes(filePath, ExceptionLogger);
            paramsOut[OutputParameterNames.ContentBase64] = Convert.ToBase64String(fileBytes);
        }
        FileInfo fileInfo = new(filePath);
        Entity fileInfoEntity = new();
        fileInfoEntity[nameof(fileInfo.Exists)] = fileInfo.Exists;
        fileInfoEntity[nameof(fileInfo.Name)] = fileInfo.Name;
        fileInfoEntity[nameof(fileInfo.Extension)] = fileInfo.Extension;
        fileInfoEntity[nameof(fileInfo.Length)] = fileInfo.Length;
        fileInfoEntity[nameof(fileInfo.FullName)] = fileInfo.FullName;
        fileInfoEntity[nameof(fileInfo.CreationTime)] = fileInfo.CreationTimeUtc;
        fileInfoEntity[nameof(fileInfo.Attributes)] = fileInfo.Attributes.ToString();
        fileInfoEntity[nameof(fileInfo.IsReadOnly)] = fileInfo.IsReadOnly;
        fileInfoEntity[nameof(fileInfo.LastAccessTime)] = fileInfo.LastAccessTimeUtc;
        fileInfoEntity[nameof(fileInfo.LastWriteTime)] = fileInfo.LastWriteTimeUtc;
        paramsOut[OutputParameterNames.FileInfo] = fileInfoEntity;

        if (Uri.TryCreate(fileInfo.FullName, UriKind.Absolute, out Uri fileUri))
        {
            Entity fileUriEntity = new();
            fileUriEntity[nameof(fileUri.AbsolutePath)] = fileUri.AbsolutePath;
            fileUriEntity[nameof(fileUri.Segments)] = fileUri.Segments;
            paramsOut[OutputParameterNames.Uri] = fileUriEntity;
        }

        if (".dll".Equals(fileInfo.Extension, StringComparison.OrdinalIgnoreCase))
        {
            string fileDirectoryPath = fileInfo.DirectoryName;
            ResolveEventHandler assemblyResolveHandler = (sender, e) =>
            {
                AssemblyName assemblyName = new(e.Name);
                string fileName = $"{assemblyName.Name}.dll";
                string filePath = Path.Combine(fileDirectoryPath, fileName);
                if (File.Exists(filePath))
                {
                    return Assembly.ReflectionOnlyLoadFrom(filePath);
                }

                return null!;
            };
            AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve += assemblyResolveHandler;
            try
            {
                Assembly assemblyInfo = Assembly.ReflectionOnlyLoadFrom(fileInfo.FullName);
                AssemblyName assemblyName = assemblyInfo.GetName();
                Entity assemblyEntity = new();
                assemblyEntity[nameof(assemblyName.Name)] = assemblyName.Name;
                assemblyEntity[nameof(assemblyName.Version)] = assemblyName.Version.ToString();
                assemblyEntity[nameof(assemblyName.ProcessorArchitecture)] = assemblyName.ProcessorArchitecture.ToString();
                assemblyEntity["PublicKeyToken"] = assemblyName.GetPublicKeyToken() is byte[] publicKeyTokenBytes ? string.Concat(publicKeyTokenBytes.Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))) : null;
                assemblyEntity[nameof(assemblyName.CultureName)] = assemblyName.CultureName;
                assemblyEntity[nameof(assemblyName.ContentType)] = assemblyName.ContentType.ToString();
                assemblyEntity[nameof(assemblyName.FullName)] = assemblyName.FullName;
                TryExtractInformationalVersionAttribute(assemblyInfo, assemblyEntity.Attributes, trace);
                paramsOut[OutputParameterNames.AssemblyName] = assemblyEntity;
            }
            catch (Exception assemblyNameExcept)
            {
                trace.Trace("{0}", assemblyNameExcept);
            }
            finally
            {
                AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve -= assemblyResolveHandler;
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031: Do not catch general exception types",
        Justification = nameof(ITracingService)
        )]
    private static void TryExtractInformationalVersionAttribute(
        Assembly reflectionAssembly,
        DataCollection<string, object> outputs,
        ITracingService trace
        )
    {
        try
        {
            CustomAttributeData? infoVersionAttrData = reflectionAssembly
                .GetCustomAttributesData()
                .FirstOrDefault(d => typeof(AssemblyInformationalVersionAttribute).FullName.Equals(d.AttributeType.FullName, StringComparison.OrdinalIgnoreCase));
            if (infoVersionAttrData is null) return;
            CustomAttributeTypedArgument infoVersionArg = infoVersionAttrData
                .ConstructorArguments.First();
            if (infoVersionArg.Value is string infoVersionValue)
            {
                outputs[nameof(AssemblyInformationalVersionAttribute.InformationalVersion)] = infoVersionValue;
            }
        }
        catch (Exception reflectionExcept)
        {
            trace.Trace("While attempting to get assembly informational version attribute: {0}", reflectionExcept);
        }
    }

    private static byte[] ReadFileBytes(string filePath, Action<Exception, LogLevel> exceptionLogger)
    {
        try { return File.ReadAllBytes(filePath); }
        catch (Exception exception)
        {
            exceptionLogger(exception, LogLevel.Critical);
            PluginHttpStatusCode statusCode = exception switch
            {
                UnauthorizedAccessException => PluginHttpStatusCode.Unauthorized,
                System.Security.SecurityException => PluginHttpStatusCode.Forbidden,
                FileNotFoundException => PluginHttpStatusCode.NotFound,
                DirectoryNotFoundException => PluginHttpStatusCode.NotFound,
                IOException => PluginHttpStatusCode.InternalServerError,
                InvalidOperationException => PluginHttpStatusCode.InternalServerError,
                _ => PluginHttpStatusCode.BadRequest,
            };
            throw new InvalidPluginExecutionException(
                message: exception.ToString(),
                status: OperationStatus.Failed,
                httpStatus: statusCode,
                errorCode: exception.HResult
                );
        }
    }
}