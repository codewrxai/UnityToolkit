using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Codewrx.Messaging
{
    /// <summary>
    /// Encodes and decodes the buffer that crosses the WebAssembly boundary, in both directions:
    /// a 4-byte little-endian length of a UTF-8 JSON array of envelopes, that JSON, then every message's bytes back to back.
    /// Each envelope that carries bytes names their place with <c>binaryOffset</c> and <c>binaryLength</c>
    /// (counted from the start of the bytes section). The JSON length is a real UTF-8 byte count, so non-ASCII text is safe.
    /// </summary>
    internal static class WebMessageEnvelopeCodec
    {
        /// <summary>Size of the JSON length header, in bytes.</summary>
        internal const int HeaderByteLength = 4;

        /// <summary>UTF-8 without a byte-order mark, so the JSON starts right after the header.</summary>
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>
        /// Encodes a batch of messages into one buffer.
        /// </summary>
        /// <param name="messages">The messages, in posting order.</param>
        /// <returns>The buffer; its whole length is meaningful.</returns>
        internal static byte[] EncodeBatch(IReadOnlyList<WebMessage> messages)
        {
            var envelopes = new JArray();
            int bytesSectionLength = 0;
            foreach (WebMessage message in messages)
            {
                envelopes.Add(BuildEnvelope(message, bytesSectionLength));
                bytesSectionLength += message.Bytes.Length;
            }

            byte[] json = Utf8.GetBytes(envelopes.ToString(Formatting.None));
            var buffer = new byte[HeaderByteLength + json.Length + bytesSectionLength];
            WriteLength(buffer, json.Length);
            Buffer.BlockCopy(json, 0, buffer, HeaderByteLength, json.Length);
            CopyBytesSection(messages, buffer, HeaderByteLength + json.Length);
            return buffer;
        }

        /// <summary>
        /// Decodes a buffer written by <see cref="EncodeBatch"/> or by the page-side script.
        /// </summary>
        /// <param name="buffer">The buffer.</param>
        /// <param name="length">How many bytes of <paramref name="buffer"/> are meaningful.</param>
        /// <returns>The messages, in order. Envelopes without a message name are skipped.</returns>
        /// <exception cref="FormatException">The header or JSON is malformed.</exception>
        internal static List<WebMessage> DecodeBatch(byte[] buffer, int length)
        {
            int jsonLength = ReadLength(buffer, length);
            string json = Utf8.GetString(buffer, HeaderByteLength, jsonLength);
            int bytesSectionStart = HeaderByteLength + jsonLength;
            var messages = new List<WebMessage>();
            foreach (JToken envelope in ParseEnvelopes(json))
            {
                WebMessage message = ReadEnvelope(envelope as JObject, buffer, bytesSectionStart, length);
                if (message != null) messages.Add(message);
            }
            return messages;
        }

        /// <summary>Builds the JSON envelope of one message.</summary>
        /// <param name="message">The message.</param>
        /// <param name="binaryOffset">Where its bytes start in the bytes section.</param>
        /// <returns>The envelope object.</returns>
        private static JObject BuildEnvelope(WebMessage message, int binaryOffset)
        {
            var envelope = new JObject
            {
                ["source"] = BridgeMessage.SourceTag,
                ["message"] = message.MessageName,
            };
            if (!message.Data.IsNull) envelope["data"] = message.Data.Token.DeepClone();
            if (message.IsRequest) envelope["requestId"] = message.RequestId;
            if (message.IsReply) envelope["replyTo"] = message.ReplyTo;
            if (message.Bytes.Length > 0)
            {
                envelope["binaryOffset"] = binaryOffset;
                envelope["binaryLength"] = message.Bytes.Length;
            }
            return envelope;
        }

        /// <summary>Copies every message's bytes into the bytes section, in order.</summary>
        /// <param name="messages">The messages.</param>
        /// <param name="buffer">The destination buffer.</param>
        /// <param name="sectionStart">Index of the first byte of the bytes section.</param>
        private static void CopyBytesSection(IReadOnlyList<WebMessage> messages, byte[] buffer, int sectionStart)
        {
            int writeIndex = sectionStart;
            foreach (WebMessage message in messages)
            {
                Buffer.BlockCopy(message.Bytes, 0, buffer, writeIndex, message.Bytes.Length);
                writeIndex += message.Bytes.Length;
            }
        }

        /// <summary>Reads one envelope into a message.</summary>
        /// <param name="envelope">The envelope object, or null when the array element was not an object.</param>
        /// <param name="buffer">The whole buffer.</param>
        /// <param name="bytesSectionStart">Index of the first byte of the bytes section.</param>
        /// <param name="length">Meaningful length of the buffer.</param>
        /// <returns>The message, or null when the envelope has no name.</returns>
        private static WebMessage ReadEnvelope(JObject envelope, byte[] buffer, int bytesSectionStart, int length)
        {
            string messageName = envelope?.Value<string>("message");
            if (string.IsNullOrEmpty(messageName)) return null;
            JToken data = envelope["data"];
            return new WebMessage(
                messageName,
                data == null ? WebMessageValue.Null : WebMessageValue.FromToken(data),
                ReadBytes(envelope, buffer, bytesSectionStart, length),
                envelope.Value<int?>("requestId") ?? WebMessage.NoRequestId,
                envelope.Value<int?>("replyTo") ?? WebMessage.NoRequestId);
        }

        /// <summary>Copies the bytes one envelope names out of the bytes section.</summary>
        /// <param name="envelope">The envelope.</param>
        /// <param name="buffer">The whole buffer.</param>
        /// <param name="bytesSectionStart">Index of the first byte of the bytes section.</param>
        /// <param name="length">Meaningful length of the buffer.</param>
        /// <returns>The bytes, or null when the envelope carries none.</returns>
        /// <exception cref="FormatException">The named range lies outside the buffer.</exception>
        private static byte[] ReadBytes(JObject envelope, byte[] buffer, int bytesSectionStart, int length)
        {
            int binaryLength = envelope.Value<int?>("binaryLength") ?? 0;
            if (binaryLength <= 0) return null;
            int start = bytesSectionStart + (envelope.Value<int?>("binaryOffset") ?? 0);
            if (start < bytesSectionStart || start + binaryLength > length)
            {
                throw new FormatException("A web message names bytes outside its buffer.");
            }
            var bytes = new byte[binaryLength];
            Buffer.BlockCopy(buffer, start, bytes, 0, binaryLength);
            return bytes;
        }

        /// <summary>Parses the JSON section, which must be an array of envelopes.</summary>
        /// <param name="json">The JSON text.</param>
        /// <returns>The envelopes.</returns>
        /// <exception cref="FormatException">The JSON is not an array.</exception>
        private static JArray ParseEnvelopes(string json)
        {
            try
            {
                return JArray.Parse(json);
            }
            catch (JsonReaderException exception)
            {
                throw new FormatException("A web message batch is not a JSON array.", exception);
            }
        }

        /// <summary>Writes the JSON length header, little-endian.</summary>
        /// <param name="buffer">The destination buffer.</param>
        /// <param name="jsonLength">The JSON byte length.</param>
        private static void WriteLength(byte[] buffer, int jsonLength)
        {
            for (int i = 0; i < HeaderByteLength; i++)
            {
                buffer[i] = (byte)((jsonLength >> (8 * i)) & 0xFF);
            }
        }

        /// <summary>Reads and checks the JSON length header.</summary>
        /// <param name="buffer">The buffer.</param>
        /// <param name="length">Meaningful length of the buffer.</param>
        /// <returns>The JSON byte length.</returns>
        /// <exception cref="FormatException">The header is missing or names more bytes than the buffer holds.</exception>
        private static int ReadLength(byte[] buffer, int length)
        {
            if (buffer == null || length < HeaderByteLength) throw new FormatException("A web message batch is shorter than its header.");
            int jsonLength = 0;
            for (int i = 0; i < HeaderByteLength; i++)
            {
                jsonLength |= buffer[i] << (8 * i);
            }
            if (jsonLength < 0 || HeaderByteLength + jsonLength > length)
            {
                throw new FormatException("A web message batch names more JSON than it holds.");
            }
            return jsonLength;
        }
    }
}
