using System;
using Newtonsoft.Json;

namespace ShortMenuLoader
{
	// Enum values are stored by name because MPN numbering differs between game builds.
	public class MenuStub
	{
		public string Name { get; set; }
		[JsonProperty(Required = Required.Always)]
		public string SourcePath { get; set; }
		[JsonProperty(Required = Required.Always)]
		public long Length { get; set; }
		public string Icon { get; set; }
		public string Description { get; set; }

		[JsonProperty(Required = Required.Always)]
		public MPN Category { get; set; }
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		public string CustomCategory { get; set; }

		[JsonProperty(Required = Required.Always)]
		public MPN ColorSetMpn { get; set; }
		public string ColorSetMenu { get; set; }

		[JsonProperty(Required = Required.Always)]
		public MaidParts.PARTS_COLOR MultiColorId { get; set; }
		public bool DelMenu { get; set; }
		public bool ManMenu { get; set; }
		public float Priority { get; set; }
		public bool Collabo { get; set; }
		[JsonProperty(Required = Required.Always)]
		public DateTime DateModified { get; set; }
	}
}
