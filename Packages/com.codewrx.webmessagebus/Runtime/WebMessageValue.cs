using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Codewrx.Messaging
{
    /// <summary>
    /// One JSON value carried by a web message: null, text, number, boolean, array or object.
    /// It is the C# side of the contract's <c>MessageData</c> type and is immutable once built.
    /// </summary>
    public sealed class WebMessageValue
    {
        /// <summary>The shared value that stands for JSON <c>null</c> (a message without data).</summary>
        public static readonly WebMessageValue Null = new WebMessageValue(JValue.CreateNull());

        /// <summary>The JSON token this value wraps. Never null; JSON null is a <see cref="JTokenType.Null"/> token.</summary>
        private readonly JToken token;

        /// <summary>
        /// Wraps a JSON token. Use the static factory methods instead from game code.
        /// </summary>
        /// <param name="token">The token to wrap. A C# null becomes JSON null.</param>
        private WebMessageValue(JToken token)
        {
            this.token = token ?? JValue.CreateNull();
        }

        /// <summary>True when the value is JSON null.</summary>
        public bool IsNull => token.Type == JTokenType.Null;

        /// <summary>The JSON type of the value, for callers that branch on it.</summary>
        public JTokenType Type => token.Type;

        /// <summary>The underlying Newtonsoft token, for advanced reads. Do not modify it.</summary>
        public JToken Token => token;

        /// <summary>Builds a text value.</summary>
        /// <param name="text">Any text, including non-ASCII. A null string becomes JSON null.</param>
        /// <returns>The text value.</returns>
        public static WebMessageValue FromText(string text) => text == null ? Null : new WebMessageValue(new JValue(text));

        /// <summary>Builds a number value.</summary>
        /// <param name="number">The number. JSON numbers are doubles on the page side.</param>
        /// <returns>The number value.</returns>
        public static WebMessageValue FromNumber(double number) => new WebMessageValue(new JValue(number));

        /// <summary>Builds a boolean value.</summary>
        /// <param name="value">The boolean.</param>
        /// <returns>The boolean value.</returns>
        public static WebMessageValue FromBoolean(bool value) => new WebMessageValue(new JValue(value));

        /// <summary>Builds an array value from other values, in order.</summary>
        /// <param name="elements">The elements. Null elements become JSON null.</param>
        /// <returns>The array value.</returns>
        public static WebMessageValue FromArray(IEnumerable<WebMessageValue> elements)
        {
            var array = new JArray();
            foreach (WebMessageValue element in elements)
            {
                array.Add(element == null ? JValue.CreateNull() : element.token.DeepClone());
            }
            return new WebMessageValue(array);
        }

        /// <summary>Builds an object value from named fields.</summary>
        /// <param name="fields">Field names and their values. Null values become JSON null.</param>
        /// <returns>The object value.</returns>
        public static WebMessageValue FromFields(IEnumerable<KeyValuePair<string, WebMessageValue>> fields)
        {
            var jsonObject = new JObject();
            foreach (KeyValuePair<string, WebMessageValue> field in fields)
            {
                jsonObject[field.Key] = field.Value == null ? JValue.CreateNull() : field.Value.token.DeepClone();
            }
            return new WebMessageValue(jsonObject);
        }

        /// <summary>
        /// Builds a value from any serializable C# object, struct, list or dictionary through Newtonsoft.Json —
        /// the C# counterpart of the Unreal plugin's wildcard <c>PostStruct</c>.
        /// </summary>
        /// <param name="source">The object to serialize. Null becomes JSON null.</param>
        /// <returns>The value.</returns>
        public static WebMessageValue FromObject(object source) => source == null ? Null : new WebMessageValue(JToken.FromObject(source));

        /// <summary>Wraps an existing Newtonsoft token. The token is copied, so later edits to it do not leak in.</summary>
        /// <param name="source">The token. Null becomes JSON null.</param>
        /// <returns>The value.</returns>
        public static WebMessageValue FromToken(JToken source) => source == null ? Null : new WebMessageValue(source.DeepClone());

        /// <summary>Parses one JSON document.</summary>
        /// <param name="json">The JSON text.</param>
        /// <returns>The parsed value.</returns>
        /// <exception cref="JsonReaderException">The text is not valid JSON.</exception>
        public static WebMessageValue Decode(string json) => new WebMessageValue(JToken.Parse(json));

        /// <summary>Writes the value as compact JSON text.</summary>
        /// <returns>The JSON text, for example <c>{"pong":true}</c>.</returns>
        public string Encode() => token.ToString(Formatting.None);

        /// <summary>Reads the value as text.</summary>
        /// <param name="fallback">Returned when the value is not text.</param>
        /// <returns>The text, or <paramref name="fallback"/>.</returns>
        public string AsText(string fallback = "") => token.Type == JTokenType.String ? (string)token : fallback;

        /// <summary>Reads the value as a number.</summary>
        /// <param name="fallback">Returned when the value is not a number.</param>
        /// <returns>The number, or <paramref name="fallback"/>.</returns>
        public double AsNumber(double fallback = 0)
        {
            bool isNumber = token.Type == JTokenType.Float || token.Type == JTokenType.Integer;
            return isNumber ? (double)token : fallback;
        }

        /// <summary>Reads the value as a boolean.</summary>
        /// <param name="fallback">Returned when the value is not a boolean.</param>
        /// <returns>The boolean, or <paramref name="fallback"/>.</returns>
        public bool AsBoolean(bool fallback = false) => token.Type == JTokenType.Boolean ? (bool)token : fallback;

        /// <summary>Reads one field of an object value.</summary>
        /// <param name="fieldName">The field name.</param>
        /// <returns>The field's value, or <see cref="Null"/> when this is not an object or has no such field.</returns>
        public WebMessageValue GetField(string fieldName)
        {
            if (!(token is JObject jsonObject)) return Null;
            return jsonObject.TryGetValue(fieldName, out JToken field) ? new WebMessageValue(field) : Null;
        }

        /// <summary>Reads one element of an array value.</summary>
        /// <param name="index">Zero-based element index.</param>
        /// <returns>The element, or <see cref="Null"/> when this is not an array or the index is out of range.</returns>
        public WebMessageValue GetElement(int index)
        {
            if (!(token is JArray array)) return Null;
            if (index < 0 || index >= array.Count) return Null;
            return new WebMessageValue(array[index]);
        }

        /// <summary>Number of elements of an array value, or fields of an object value; zero otherwise.</summary>
        public int Count => token is JContainer container ? container.Count : 0;

        /// <summary>
        /// Converts the value into a C# type through Newtonsoft.Json — the counterpart of the Unreal plugin's
        /// <c>ToStruct</c>.
        /// </summary>
        /// <typeparam name="T">The type to read into.</typeparam>
        /// <returns>The converted object.</returns>
        /// <exception cref="JsonException">The value does not fit <typeparamref name="T"/>.</exception>
        public T ToObject<T>() => token.ToObject<T>();

        /// <summary>True when both values hold the same JSON.</summary>
        /// <param name="other">The value to compare with.</param>
        /// <returns>Whether the two JSON trees are equal.</returns>
        public bool JsonEquals(WebMessageValue other) => other != null && JToken.DeepEquals(token, other.token);

        /// <summary>The value as compact JSON, for logs.</summary>
        /// <returns>The JSON text.</returns>
        public override string ToString() => Encode();
    }
}
