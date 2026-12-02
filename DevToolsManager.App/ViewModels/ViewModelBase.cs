using CommunityToolkit.Mvvm.ComponentModel;

namespace DevToolsManager.App.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
    /// <summary>Short status shown under the page's entry in the navigation sidebar.</summary>
    public virtual string NavSubtitle => "";
}
