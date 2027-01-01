using System;

namespace ShortMenuLoader
{
	// Enum values are stored by name because MPN numbering differs between game builds.
	public class MenuStub
	{
		public string Name { get; set; }
		public string SourcePath { get; set; }
		public long Length { get; set; }
		public string Icon { get; set; }
		public string Description { get; set; }

		public MPN Category { get; set; }

		public MPN ColorSetMpn { get; set; }
		public string ColorSetMenu { get; set; }

		public MaidParts.PARTS_COLOR MultiColorId { get; set; }
		public bool DelMenu { get; set; }
		public bool ManMenu { get; set; }
		public float Priority { get; set; }
		public bool LegacyMenu { get; set; }
		public DateTime DateModified { get; set; }
	}
}
