using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KSeF.Services.Tests.Connector
{
	//Serializacja JSON, taka sama jak w module "json" programu Connector (VBA):
	//wszystkie znaki spoza ASCII zapisuje jako \uXXXX, a ukośnik jako "\/".
	internal static class ConnectorJson
	{
		public static string Serialize(JsonNode? node)
		{
			var result = new StringBuilder();
			Append(result, node);
			return result.ToString();
		}

		//Przygotowuje pole "body" żądań ogólnych (jak funkcja Rest() Connectora): 
		//apostrofy zapisuje jako \u0027, a potem w miejsce cudzysłowów wstawia apostrofy
		public static string SerializeBody(JsonNode node) => Serialize(node).Replace("'", @"\u0027").Replace('"', '\'');

		private static void Append(StringBuilder result, JsonNode? node)
		{
			switch (node)
			{
				case null:
					result.Append("null");
					break;
				case JsonObject obj:
					result.Append('{');
					foreach (var (key, value) in obj)
					{
						if (result[^1] != '{') result.Append(',');
						result.Append('"').Append(key).Append("\":");
						Append(result, value);
					}
					result.Append('}');
					break;
				case JsonArray array:
					result.Append('[');
					for (int i = 0; i < array.Count; i++)
					{
						if (i > 0) result.Append(',');
						Append(result, array[i]);
					}
					result.Append(']');
					break;
				default:
					if (node.GetValueKind() == JsonValueKind.String) AppendText(result, node.GetValue<string>());
					else result.Append(node.ToJsonString());
					break;
			}
		}

		private static void AppendText(StringBuilder result, string text)
		{
			result.Append('"');
			foreach (var c in text)
				result.Append(c switch
				{
					'"' => "\\\"",
					'\\' => @"\\",
					'/' => @"\/",
					'\b' => @"\b",
					'\f' => @"\f",
					'\n' => @"\n",
					'\r' => @"\r",
					'\t' => @"\t",
					> (char)31 and < (char)127 => c.ToString(),
					_ => @"\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture)
				});
			result.Append('"');
		}
	}
}
