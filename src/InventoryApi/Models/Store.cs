using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Models;

/// <summary>門市：食材、商品、店長與員工都歸屬於某一家門市</summary>
public class Store
{
    public int Id { get; set; }

    [MaxLength(100)]
    public string Name { get; set; } = "";
}
