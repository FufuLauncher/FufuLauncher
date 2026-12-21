/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FufuLauncher.Models;

public class DocItem : ObservableObject
{
    private string _title = string.Empty;
    private string _category = string.Empty;

    [JsonPropertyName("title")]
    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    [JsonPropertyName("file")]
    public string File
    {
        get;
        set;
    } = string.Empty;

    [JsonPropertyName("author")]
    public string Author
    {
        get;
        set;
    } = string.Empty;

    [JsonIgnore]
    public string Category
    {
        get => _category;
        set => SetProperty(ref _category, value);
    }
}