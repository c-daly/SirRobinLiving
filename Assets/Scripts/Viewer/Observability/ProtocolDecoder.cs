using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SirRobin.Viewer.Observability
{
    public static class ProtocolDecoder
    {
        public const string Protocol = "sirrobin-observability/2";
        public const string LegacyProtocol = "sirrobin-observability/1";

        private static readonly string[] SessionFields =
        {
            "kind", "protocol", "session_id", "simulation", "metrics", "record_types", "relationship_types", "configuration"
        };

        private static readonly string[] RecordFields =
        {
            "kind", "session_id", "sequence", "record_id", "record_type", "step", "time_s", "subjects", "links", "payload", "provenance"
        };

        public static DecodedMessage DecodeLine(string line)
        {
            var root = ParseObject(line);
            var kind = RequireString(root, "kind", "message");
            if (kind == "session")
            {
                RequireExactFields(root, "session", SessionFields);
                return DecodedMessage.FromDescriptor(DecodeDescriptor(root));
            }

            if (kind == "record")
            {
                RequireExactFields(root, "record", RecordFields);
                return DecodedMessage.FromRecord(DecodeRecord(root));
            }

            throw new ProtocolException("kind must be exactly 'session' or 'record'.");
        }

        private static JObject ParseObject(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                throw new ProtocolException("A protocol line must be a non-empty JSON object.");
            ValidateStrictJsonTokens(line);

            try
            {
                using (var textReader = new StringReader(line))
                using (var reader = new JsonTextReader(textReader)
                {
                    DateParseHandling = DateParseHandling.None,
                    FloatParseHandling = FloatParseHandling.Double
                })
                {
                    var settings = new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                    };
                    var root = JObject.Load(reader, settings);
                    if (reader.Read())
                        throw new ProtocolException("A protocol line must contain exactly one JSON object.");
                    return root;
                }
            }
            catch (ProtocolException)
            {
                throw;
            }
            catch (JsonException exception)
            {
                throw new ProtocolException("Malformed protocol JSON.", exception);
            }
        }

        private static SessionDescriptor DecodeDescriptor(JObject source)
        {
            var protocol = RequireString(source, "protocol", "session");
            if (protocol != Protocol && protocol != LegacyProtocol)
                throw new ProtocolException(
                    "protocol must be '" + Protocol + "' or '" + LegacyProtocol + "'.");
            var configuration = RequireObject(source, "configuration", "session");
            RequireFiniteNumbers(configuration, "session.configuration");

            return new SessionDescriptor
            {
                Protocol = protocol,
                SessionId = RequireIdentifier(source, "session_id", "session"),
                Simulation = RequireIdentifier(source, "simulation", "session"),
                Metrics = DecodeMetrics(RequireArray(source, "metrics", "session")),
                RecordTypes = DecodeRecordTypes(RequireArray(source, "record_types", "session")),
                RelationshipTypes = DecodeRelationshipTypes(RequireArray(source, "relationship_types", "session")),
                Configuration = configuration
            };
        }

        private static RecordEnvelope DecodeRecord(JObject source)
        {
            var sequence = RequirePositiveLong(source, "sequence", "record");
            var payload = RequireObject(source, "payload", "record");
            var provenance = RequireObject(source, "provenance", "record");
            RequireFiniteNumbers(payload, "record.payload");
            RequireFiniteNumbers(provenance, "record.provenance");
            return new RecordEnvelope
            {
                SessionId = RequireIdentifier(source, "session_id", "record"),
                Sequence = sequence,
                RecordId = RequireIdentifier(source, "record_id", "record"),
                RecordType = RequireIdentifier(source, "record_type", "record"),
                Step = ReadNonNegativeLongOrNull(source, "step", "record"),
                TimeS = ReadFiniteNonNegativeDoubleOrNull(source, "time_s", "record"),
                Subjects = DecodeSubjects(RequireArray(source, "subjects", "record"), "record.subjects"),
                Links = DecodeLinks(RequireArray(source, "links", "record")),
                Payload = payload,
                Provenance = provenance
            };
        }

        private static MetricDefinition[] DecodeMetrics(JArray values)
        {
            var result = new MetricDefinition[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                var value = RequireObjectValue(values[i], "metrics[" + i + "]");
                RequireExactFields(value, "metrics[" + i + "]", new[] { "key", "label", "unit" });
                result[i] = new MetricDefinition
                {
                    Key = RequireIdentifier(value, "key", "metrics[" + i + "]"),
                    Label = RequireIdentifier(value, "label", "metrics[" + i + "]"),
                    Unit = RequireIdentifier(value, "unit", "metrics[" + i + "]")
                };
            }

            return result;
        }

        private static RecordTypeDefinition[] DecodeRecordTypes(JArray values)
        {
            var result = new RecordTypeDefinition[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                var value = RequireObjectValue(values[i], "record_types[" + i + "]");
                RequireExactFields(value, "record_types[" + i + "]", new[] { "key", "label", "priority" });
                var priority = RequireInteger(value, "priority", "record_types[" + i + "]");
                if (priority < 0 || priority > 3)
                    throw new ProtocolException("record_types[" + i + "].priority must be in the range 0 through 3.");
                result[i] = new RecordTypeDefinition
                {
                    Key = RequireIdentifier(value, "key", "record_types[" + i + "]"),
                    Label = RequireIdentifier(value, "label", "record_types[" + i + "]"),
                    Priority = priority
                };
            }

            return result;
        }

        private static RelationshipDefinition[] DecodeRelationshipTypes(JArray values)
        {
            var result = new RelationshipDefinition[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                var value = RequireObjectValue(values[i], "relationship_types[" + i + "]");
                RequireExactFields(value, "relationship_types[" + i + "]", new[] { "key", "label" });
                result[i] = new RelationshipDefinition
                {
                    Key = RequireIdentifier(value, "key", "relationship_types[" + i + "]"),
                    Label = RequireIdentifier(value, "label", "relationship_types[" + i + "]")
                };
            }

            return result;
        }

        private static SubjectRef[] DecodeSubjects(JArray values, string context)
        {
            var result = new SubjectRef[values.Count];
            for (var i = 0; i < values.Count; i++)
                result[i] = DecodeSubject(RequireObjectValue(values[i], context + "[" + i + "]"), context + "[" + i + "]");
            return result;
        }

        private static SubjectRef DecodeSubject(JObject source, string context)
        {
            RequireExactFields(source, context, new[] { "kind", "id", "label" });
            return new SubjectRef
            {
                Kind = RequireIdentifier(source, "kind", context),
                Id = RequireIdentifier(source, "id", context),
                Label = RequireIdentifier(source, "label", context)
            };
        }

        private static RecordLink[] DecodeLinks(JArray values)
        {
            var result = new RecordLink[values.Count];
            for (var i = 0; i < values.Count; i++)
            {
                var context = "links[" + i + "]";
                var source = RequireObjectValue(values[i], context);
                RequireExactFields(source, context, new[] { "rel", "record_id", "subject", "label" });

                var recordId = ReadOptionalIdentifier(source, "record_id", context);
                SubjectRef subject = null;
                var subjectToken = source["subject"];
                if (subjectToken != null && subjectToken.Type != JTokenType.Null)
                    subject = DecodeSubject(RequireObjectValue(subjectToken, context + ".subject"), context + ".subject");
                if (recordId == null && subject == null)
                    throw new ProtocolException(context + " must target a record_id or subject.");

                result[i] = new RecordLink
                {
                    Rel = RequireIdentifier(source, "rel", context),
                    RecordId = recordId,
                    Subject = subject,
                    Label = RequireString(source, "label", context)
                };
            }

            return result;
        }

        private static void RequireExactFields(JObject source, string context, string[] fields)
        {
            RequireAllowedFields(source, context, fields, fields);
        }

        private static void RequireAllowedFields(JObject source, string context, string[] allowed, string[] required)
        {
            var allowedNames = new HashSet<string>(allowed, StringComparer.Ordinal);
            foreach (var property in source.Properties())
            {
                if (!allowedNames.Contains(property.Name))
                    throw new ProtocolException(context + " contains unknown field '" + property.Name + "'.");
            }

            foreach (var field in required)
            {
                if (source[field] == null)
                    throw new ProtocolException(context + " is missing required field '" + field + "'.");
            }
        }

        private static string RequireIdentifier(JObject source, string field, string context)
        {
            var value = RequireString(source, field, context);
            if (string.IsNullOrEmpty(value))
                throw new ProtocolException(context + "." + field + " must be a non-empty string.");
            return value;
        }

        private static string RequireString(JObject source, string field, string context)
        {
            var token = source[field];
            if (token == null || token.Type != JTokenType.String)
                throw new ProtocolException(context + "." + field + " must be a string.");
            return token.Value<string>();
        }

        private static string ReadOptionalIdentifier(JObject source, string field, string context)
        {
            var token = source[field];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.String || string.IsNullOrEmpty(token.Value<string>()))
                throw new ProtocolException(context + "." + field + " must be a non-empty string or null.");
            return token.Value<string>();
        }

        private static void ValidateStrictJsonTokens(string line)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(line);
                var reader = new System.Text.Json.Utf8JsonReader(
                    bytes,
                    new System.Text.Json.JsonReaderOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = System.Text.Json.JsonCommentHandling.Disallow
                    });
                while (reader.Read())
                {
                }
            }
            catch (System.Text.Json.JsonException exception)
            {
                throw new ProtocolException("Malformed protocol JSON.", exception);
            }
        }

        private static JObject RequireObject(JObject source, string field, string context)
        {
            return RequireObjectValue(source[field], context + "." + field);
        }

        private static JObject RequireObjectValue(JToken token, string context)
        {
            var value = token as JObject;
            if (value == null)
                throw new ProtocolException(context + " must be a non-null object.");
            return value;
        }

        private static JArray RequireArray(JObject source, string field, string context)
        {
            var value = source[field] as JArray;
            if (value == null)
                throw new ProtocolException(context + "." + field + " must be a non-null array.");
            return value;
        }

        private static long RequirePositiveLong(JObject source, string field, string context)
        {
            var value = RequireLong(source, field, context);
            if (value <= 0)
                throw new ProtocolException(context + "." + field + " must be greater than zero.");
            return value;
        }

        private static long? ReadNonNegativeLongOrNull(JObject source, string field, string context)
        {
            var token = source[field];
            if (token.Type == JTokenType.Null)
                return null;
            var value = RequireLong(source, field, context);
            if (value < 0)
                throw new ProtocolException(context + "." + field + " must be non-negative.");
            return value;
        }

        private static long RequireLong(JObject source, string field, string context)
        {
            var token = source[field];
            if (token == null || token.Type != JTokenType.Integer)
                throw new ProtocolException(context + "." + field + " must be an integer.");
            try
            {
                return token.Value<long>();
            }
            catch (Exception exception)
            {
                throw new ProtocolException(context + "." + field + " is outside the supported integer range.", exception);
            }
        }

        private static int RequireInteger(JObject source, string field, string context)
        {
            var value = RequireLong(source, field, context);
            if (value < int.MinValue || value > int.MaxValue)
                throw new ProtocolException(context + "." + field + " is outside the supported integer range.");
            return (int)value;
        }

        private static double? ReadFiniteNonNegativeDoubleOrNull(JObject source, string field, string context)
        {
            var token = source[field];
            if (token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw new ProtocolException(context + "." + field + " must be a number or null.");
            var value = token.Value<double>();
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
                throw new ProtocolException(context + "." + field + " must be finite and non-negative.");
            return value;
        }

        private static void RequireFiniteNumbers(JToken token, string context)
        {
            if (token.Type == JTokenType.Float)
            {
                var value = token.Value<double>();
                if (double.IsNaN(value) || double.IsInfinity(value))
                    throw new ProtocolException(context + " contains a non-finite number.");
                return;
            }

            var objectValue = token as JObject;
            if (objectValue != null)
            {
                foreach (var property in objectValue.Properties())
                    RequireFiniteNumbers(property.Value, context + "." + property.Name);
                return;
            }

            var arrayValue = token as JArray;
            if (arrayValue != null)
            {
                for (var i = 0; i < arrayValue.Count; i++)
                    RequireFiniteNumbers(arrayValue[i], context + "[" + i + "]");
            }
        }
    }
}
