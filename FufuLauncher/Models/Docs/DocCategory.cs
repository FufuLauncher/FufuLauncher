/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FufuLauncher.Models;

public class DocCategory : ObservableObject
{
    private string _categoryName = string.Empty;

    [JsonPropertyName("category")]
    public string CategoryName
    {
        get => _categoryName;
        set => SetProperty(ref _categoryName, value);
    }

    [JsonPropertyName("items")]
    public List<DocItem> Items
    {
        get;
        set;
    } = new();
}