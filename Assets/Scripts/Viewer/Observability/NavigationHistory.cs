using System;
using System.Collections.Generic;

namespace SirRobin.Viewer.Observability
{
    public sealed class NavigationHistory
    {
        private readonly List<string> branch = new List<string>();
        private int position = -1;

        public string CurrentRecordId => position >= 0 ? branch[position] : null;

        public IReadOnlyList<string> Breadcrumbs
        {
            get
            {
                if (position < 0)
                    return Array.Empty<string>();
                return Array.AsReadOnly(branch.GetRange(0, position + 1).ToArray());
            }
        }

        public void Open(string recordId)
        {
            if (string.IsNullOrEmpty(recordId))
                throw new ArgumentException("Record ID must be non-empty.", nameof(recordId));
            if (position + 1 < branch.Count)
                branch.RemoveRange(position + 1, branch.Count - position - 1);
            branch.Add(recordId);
            position = branch.Count - 1;
        }

        public string Back()
        {
            if (position <= 0)
                return null;
            position--;
            return branch[position];
        }

        public string Forward()
        {
            if (position < 0 || position + 1 >= branch.Count)
                return null;
            position++;
            return branch[position];
        }
    }
}
