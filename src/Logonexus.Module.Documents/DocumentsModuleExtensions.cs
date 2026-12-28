using Logonexus.Core.Interfaces;
using Logonexus.Module.Documents.Parsers;
using Logonexus.Module.Documents.Services;
using Logonexus.Module.Documents.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Logonexus.Module.Documents;

public static class DocumentsModuleExtensions
{
    public static IServiceCollection AddDocumentsModule(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        var storageOpts = services.AddOptions<FileStorageOptions>();
        if (configuration is not null)
        {
            storageOpts.Bind(configuration.GetSection(FileStorageOptions.SectionName));
        }

        services.TryAddSingleton<TxtParser>();
        services.TryAddSingleton<IFileStorageService, LocalVolumeFileStorageService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, MarkdownDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, PdfDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, DocxDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, XlsxDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, ImageDocumentParser>());
        services.TryAddSingleton<DocumentParserRegistry>();

        return services;
    }
}
