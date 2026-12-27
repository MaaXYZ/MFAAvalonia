using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using System;

namespace MFAAvalonia.Extensions;

public class ServiceProviderExtension : MarkupExtension
{
    public Type ServiceType { get; set; }


    public bool DeferView { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (Design.IsDesignMode)
        {
            return CreateDesignTimeInstance(ServiceType);
        }

        if (DeferView)
        {
            var type = ServiceType;
            return new DeferredView(() => (Control)App.Services.GetRequiredService(type));
        }

        return App.Services.GetRequiredService(ServiceType);
    }

    // 预览时创建模拟实例（避免预览报错，可根据需要自定义）
    private object CreateDesignTimeInstance(Type serviceType)
    {
        // 这里可以返回模拟数据的实例，比如用 Activator.CreateInstance（前提是服务有默认构造函数）
        try
        {
            return Activator.CreateInstance(serviceType)!;
        }
        catch
        {
            // 若没有默认构造函数，可手动创建模拟实例（示例）
            throw new InvalidOperationException($"未为 {serviceType.Name} 配置设计时实例");
        }
    }
}

// Keep DI resolution on the UI thread. A page removed from navigation retains its state.
internal sealed class DeferredView(Func<Control> create) : Decorator
{
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Child ??= create();
    }
}
