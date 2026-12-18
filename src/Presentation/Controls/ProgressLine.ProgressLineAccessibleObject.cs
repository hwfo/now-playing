using System;
using System.Globalization;

namespace NowPlaying.Presentation.Controls
{
    internal sealed partial class ProgressLine
    {
        private sealed class ProgressLineAccessibleObject : ControlAccessibleObject
        {
            private readonly ProgressLine _owner;

            public ProgressLineAccessibleObject(ProgressLine owner) : base(owner)
            {
                _owner = owner;
            }

            public override string Value
            {
                get { return ((int)Math.Round(_owner.Value * 100)).ToString(CultureInfo.InvariantCulture) + "%"; }
                set { base.Value = value; }
            }
        }
    }
}
