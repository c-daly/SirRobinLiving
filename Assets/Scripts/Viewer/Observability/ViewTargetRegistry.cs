using System;
using System.Collections.Generic;
using UnityEngine;

namespace SirRobin.Viewer.Observability
{
    public sealed class ViewTargetRegistry
    {
        private readonly Dictionary<SubjectKey, WeakReference<GameObject>> targets =
            new Dictionary<SubjectKey, WeakReference<GameObject>>();

        public void Register(SubjectRef subject, GameObject target)
        {
            ValidateSubject(subject);
            if (target == null)
                throw new ArgumentNullException(nameof(target));
            targets[new SubjectKey(subject.Kind, subject.Id)] = new WeakReference<GameObject>(target);
        }

        public bool Unregister(SubjectRef subject)
        {
            ValidateSubject(subject);
            return targets.Remove(new SubjectKey(subject.Kind, subject.Id));
        }

        public bool TryGet(string kind, string id, out GameObject target)
        {
            var key = new SubjectKey(kind, id);
            if (targets.TryGetValue(key, out var reference) &&
                reference.TryGetTarget(out target) && target != null)
                return true;

            targets.Remove(key);
            target = null;
            return false;
        }

        private static void ValidateSubject(SubjectRef subject)
        {
            if (subject == null)
                throw new ArgumentNullException(nameof(subject));
            if (string.IsNullOrEmpty(subject.Kind) || string.IsNullOrEmpty(subject.Id))
                throw new ArgumentException("Subject kind and ID must be non-empty.", nameof(subject));
        }

        private readonly struct SubjectKey : IEquatable<SubjectKey>
        {
            private readonly string kind;
            private readonly string id;

            internal SubjectKey(string kind, string id)
            {
                this.kind = kind;
                this.id = id;
            }

            public bool Equals(SubjectKey other)
            {
                return string.Equals(kind, other.kind, StringComparison.Ordinal) &&
                       string.Equals(id, other.id, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is SubjectKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((kind != null ? StringComparer.Ordinal.GetHashCode(kind) : 0) * 397) ^
                           (id != null ? StringComparer.Ordinal.GetHashCode(id) : 0);
                }
            }
        }
    }
}
