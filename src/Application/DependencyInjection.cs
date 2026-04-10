using Application.Abstractions.Decorators;
using Application.Abstractions.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // Decorate all handlers registered by modules (must be called AFTER module DIs)
        // Order: innermost registered first, outermost last
        // Final call stack: Logging → Validation → Transactional → actual handler

        services.Decorate(typeof(ICommandHandler<>),  typeof(TransactionalCommandDecorator<>));
        services.Decorate(typeof(ICommandHandler<>),  typeof(ValidationCommandDecorator<>));
        services.Decorate(typeof(ICommandHandler<>),  typeof(LoggingCommandDecorator<>));

        services.Decorate(typeof(ICommandHandler<,>), typeof(TransactionalCommandDecorator<,>));
        services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationCommandDecorator<,>));
        services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingCommandDecorator<,>));

        services.Decorate(typeof(IQueryHandler<,>),   typeof(CachingQueryDecorator<,>));
        services.Decorate(typeof(IQueryHandler<,>),   typeof(ValidationQueryDecorator<,>));
        services.Decorate(typeof(IQueryHandler<,>),   typeof(LoggingQueryDecorator<,>));

        services.AddScoped<IDispatcher, Dispatcher>();

        return services;
    }
}
