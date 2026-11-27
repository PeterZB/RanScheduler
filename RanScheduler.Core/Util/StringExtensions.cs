using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Util
{
    public static class StringExtensions
    {
        public static T[] CommaStringToArray<T>(this string source)
        {
            var idStr = source.Split(',').ToArray();
            T[] idArray = new T[idStr.Length];
            var converter = TypeDescriptor.GetConverter(typeof(T));
            for (int i = 0; i < idStr.Length; i++)
            {
                idArray[i] = (T)converter.ConvertTo(idStr[i].Trim(), typeof(T));
            }
            return idArray;
        }
    }
}
