using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace LiteEntitySystem.Internal
{
    // At schema construction time LES knows the field types but has no object yet.
    // Keep indexes until the first entity (and its readonly syncable fields) has been constructed.
    internal sealed class NativeFieldOffsets
    {
        private readonly List<(FieldInfo Field, int Parent)> _fields = new();

        internal int Record(FieldInfo field, int parent)
        {
            _fields.Add((field, parent));
            return _fields.Count - 1;
        }

        internal int[] Resolve(object entity)
        {
#if NET8_0_OR_GREATER
            var offsets = new int[_fields.Count];
            for (int i = 0; i < offsets.Length; i++)
            {
                var (field, parent) = _fields[i];
                var owner = parent < 0 ? entity : _fields[parent].Field.GetValue(entity)
                    ?? throw new InvalidOperationException($"Uninitialized syncable field: {_fields[parent].Field}");
                var location = TypedReference.MakeTypedReference(owner, new[] { field });
                if (field.FieldType.IsValueType)
                {
                    // Dispatch through the actual SyncVar<T>, including enum T with an integral wire processor.
                    offsets[i] = ((INativeSyncVarOffset)field.GetValue(owner)).Measure(owner, location);
                }
                else
                {
                    // Only reference types enter this generic method, so Native AOT can share its native code.
                    var measure = typeof(NativeFieldOffsets).GetMethod(nameof(MeasureReference),
                        BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(field.FieldType)
                        .CreateDelegate<MeasureField>();
                    offsets[i] = measure(owner, location);
                }
            }
            return offsets;
#else
            throw new PlatformNotSupportedException();
#endif
        }

#if NET8_0_OR_GREATER
        private delegate int MeasureField(object owner, TypedReference location);

        private static int MeasureReference<T>(object owner, TypedReference location) where T : class =>
            Measure(owner, ref __refvalue(location, T));

        internal static unsafe int Measure<T>(object owner, ref T field)
        {
            // RefMagic offsets are relative to the object reference itself. Pin the interior
            // reference across the subtraction so both addresses describe the same GC location.
            fixed (byte* address = &Unsafe.As<T, byte>(ref field))
                return checked((int)(address - (byte*)Unsafe.As<object, IntPtr>(ref owner)));
        }
#endif
    }

#if NET8_0_OR_GREATER
    internal interface INativeSyncVarOffset
    {
        int Measure(object owner, TypedReference location);
    }
#endif
}
