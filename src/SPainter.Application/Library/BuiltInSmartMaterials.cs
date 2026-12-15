using System.Text.Json.Nodes;

namespace SPainter.Application.Library;

/// <summary>Smart materials that ship with SPainter (procedural, no images): layer specs, bottom first.</summary>
public static class BuiltInSmartMaterials
{
    public sealed record Entry(string Name, string Description, string Json)
    {
        public JsonArray Layers => (JsonNode.Parse(Json) as JsonArray)!;
    }

    public static IReadOnlyList<Entry> All { get; } =
    [
        new("Worn Painted Metal", "Steel under blue paint, worn on edges, dirt in cavities.", """
        [ {"name":"Steel","type":"fill","parameters":{"baseColor":"#8C8C8C","metallic":1,"roughness":0.32}},
          {"name":"Paint","type":"fill","parameters":{"baseColor":"#2E5E8C","metallic":0,"roughness":0.5,"height":0.3},
           "masks":[{"type":"sp.mask.edgeWear","parameters":{"amount":0.55,"sharpness":0.75,"invert":true}}]},
          {"name":"Dirt","type":"fill","parameters":{"baseColor":"#3A2E24","metallic":0,"roughness":0.9,"useHeight":false},"masks":[{"type":"sp.mask.dirt"}]} ]
        """),
        new("Rusty Iron", "Dark iron with rust patches from noise and cavities.", """
        [ {"name":"Iron","type":"fill","parameters":{"baseColor":"#4A4A4E","metallic":1,"roughness":0.45}},
          {"name":"Rust","type":"fill","parameters":{"baseColor":"#7A3A16","metallic":0,"roughness":0.85,"height":0.25},
           "masks":[{"type":"sp.mask.noise","parameters":{"scale":5,"contrast":0.6,"balance":-0.1}},{"type":"sp.mask.dirt","blend":"Max","parameters":{"amount":0.6}}]},
          {"name":"Rust Variation","type":"fill","parameters":{"baseColor":"#A85A24","useRoughness":false,"useMetallic":false,"useSpecular":false,"useHeight":false},"opacity":0.6,
           "masks":[{"type":"sp.mask.cells","parameters":{"scale":14,"contrast":0.5}}]} ]
        """),
        new("Brushed Aluminium", "Bright metal with fine brush lines and smudges.", """
        [ {"name":"Aluminium","type":"fill","parameters":{"baseColor":"#C9CCD1","metallic":1,"roughness":0.34}},
          {"name":"Brush Lines","type":"fill","parameters":{"roughness":0.5,"useColor":false,"useMetallic":false,"useSpecular":false,"height":0.04},"opacity":0.7,
           "masks":[{"type":"sp.mask.scratches","parameters":{"scale":30,"contrast":0.4}}]},
          {"name":"Smudges","type":"fill","parameters":{"roughness":0.55,"useColor":false,"useMetallic":false,"useSpecular":false,"useHeight":false},"opacity":0.4,
           "masks":[{"type":"sp.mask.noise","parameters":{"scale":7,"contrast":0.4}}]} ]
        """),
        new("Gold", "Polished gold with slight roughness variation.", """
        [ {"name":"Gold","type":"fill","parameters":{"baseColor":"#E8B45A","metallic":1,"roughness":0.18}},
          {"name":"Smudges","type":"fill","parameters":{"roughness":0.4,"useColor":false,"useMetallic":false,"useSpecular":false,"useHeight":false},"opacity":0.5,
           "masks":[{"type":"sp.mask.noise","parameters":{"scale":10,"contrast":0.3}}]} ]
        """),
        new("Black Rubber", "Matte rubber, dusty on top.", """
        [ {"name":"Rubber","type":"fill","parameters":{"baseColor":"#1C1C1E","metallic":0,"roughness":0.8}},
          {"name":"Dust","type":"fill","parameters":{"baseColor":"#8A8070","roughness":1,"useHeight":false},"opacity":0.6,
           "masks":[{"type":"sp.mask.direction","parameters":{"spread":0.4}},{"type":"sp.mask.noise","blend":"Multiply","parameters":{"scale":20}}]} ]
        """),
        new("Scratched Plastic", "Glossy orange plastic with light scratches on edges.", """
        [ {"name":"Plastic","type":"fill","parameters":{"baseColor":"#D8621E","metallic":0,"roughness":0.3}},
          {"name":"Scuffs","type":"fill","parameters":{"baseColor":"#F0B080","roughness":0.6,"useMetallic":false,"useHeight":false},
           "masks":[{"type":"sp.mask.edgeWear","parameters":{"amount":0.4,"sharpness":0.9,"breakupAmount":0.8}}]} ]
        """),
        new("Concrete", "Gray concrete with height noise and dark cavities.", """
        [ {"name":"Concrete","type":"fill","parameters":{"baseColor":"#8E8B85","metallic":0,"roughness":0.9}},
          {"name":"Pores","type":"fill","parameters":{"baseColor":"#5E5A54","roughness":1,"height":-0.4},
           "masks":[{"type":"sp.mask.cells","parameters":{"scale":40,"contrast":0.8,"balance":-0.4}}]},
          {"name":"Grime","type":"fill","parameters":{"baseColor":"#3E3B36","roughness":1,"useHeight":false},"masks":[{"type":"sp.mask.dirt","parameters":{"amount":0.6}}]} ]
        """),
    ];
}
