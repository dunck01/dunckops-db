using MongoDB.Bson;

namespace DunckOps.Infrastructure.Adapters;

internal static class MongoReadOnlyQueryGuard
{
    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal)
    {
        "$eq", "$ne", "$gt", "$gte", "$lt", "$lte", "$in", "$nin", "$and", "$or", "$nor", "$not",
        "$exists", "$type", "$all", "$elemMatch", "$size", "$regex", "$options", "$expr",
        "$literal", "$sum", "$avg", "$min", "$max", "$first", "$last", "$push", "$addToSet",
        "$add", "$subtract", "$multiply", "$divide", "$mod", "$abs", "$round", "$ceil", "$floor",
        "$concat", "$toLower", "$toUpper", "$substr", "$substrBytes", "$substrCP", "$ifNull", "$cond",
        "$switch", "$toString", "$toInt", "$toLong", "$toDouble", "$convert", "$arrayElemAt", "$isArray"
    };
    private static readonly HashSet<string> Stages = new(StringComparer.Ordinal)
    { "$match", "$project", "$sort", "$skip", "$limit", "$group", "$count", "$unwind", "$addFields", "$set", "$unset", "$replaceRoot", "$replaceWith" };

    public static void Document(BsonValue value)
    {
        if (value.IsBsonJavaScript || value.IsBsonJavaScriptWithScope) Reject();
        if (value is BsonDocument document)
            foreach (var element in document)
            {
                if (element.Name.StartsWith('$') && !Operators.Contains(element.Name)) Reject();
                Document(element.Value);
            }
        else if (value is BsonArray array)
            foreach (var child in array) Document(child);
    }

    public static List<BsonDocument> Pipeline(BsonArray pipeline, int maxRows)
    {
        var result = new List<BsonDocument>();
        foreach (var value in pipeline)
        {
            if (value is not BsonDocument stage || stage.ElementCount != 1 || !Stages.Contains(stage.GetElement(0).Name)) Reject();
            var element = value.AsBsonDocument.GetElement(0);
            if (element.Name == "$limit") PositiveLimit(element.Value, maxRows);
            Document(element.Value);
            result.Add(value.AsBsonDocument);
        }
        result.Add(new BsonDocument("$limit", maxRows));
        return result;
    }

    public static int PositiveLimit(BsonValue value, int maxRows)
    {
        if (!(value.IsInt32 || value.IsInt64) || value.ToInt64() < 1 || value.ToInt64() > int.MaxValue) Reject();
        return (int)Math.Min(value.ToInt64(), maxRows);
    }

    public static void Collection(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("system.", StringComparison.Ordinal) || name.Contains('$') || name.Contains('\0')) Reject();
    }

    public static void Reject() => throw new ArgumentException("Comando, filtro ou pipeline MongoDB fora da allowlist de leitura.");
}
