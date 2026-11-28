using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HowToFishTrainer.App;

[JsonConverter(typeof(AnimalCountSettingsConverter))]
public sealed class AnimalCountSettings : Dictionary<string,int> { }
public sealed class AnimalCountSettingsConverter : JsonConverter<AnimalCountSettings>
{
    public override AnimalCountSettings Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
    {
        using var doc=JsonDocument.ParseValue(ref reader);var result=new AnimalCountSettings();
        if(doc.RootElement.ValueKind==JsonValueKind.Object)
            foreach(var p in doc.RootElement.EnumerateObject())
                if(p.Value.ValueKind==JsonValueKind.Number&&p.Value.TryGetInt32(out int count)&&count>=1&&count<=FunEventDefinitions.MaxWaveEntities&&FunEventDefinitions.All.Any(d=>d.HasEditableCount&&d.Id==p.Name))result[p.Name]=count;
        return result;
    }
    public override void Write(Utf8JsonWriter writer,AnimalCountSettings value,JsonSerializerOptions options)
    {writer.WriteStartObject();foreach(var p in value)writer.WriteNumber(p.Key,p.Value);writer.WriteEndObject();}
}
