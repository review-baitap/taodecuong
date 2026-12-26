using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace ExamPlatform
{
    public static class JsonHelper
    {
        public static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            ser.RecursionLimit = 200;
            return ser;
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static T Deserialize<T>(string json)
        {
            if (string.IsNullOrEmpty(json)) return default(T);
            return CreateSerializer().Deserialize<T>(json);
        }

        public static Dictionary<string, object> DeserializeDict(string json)
        {
            if (string.IsNullOrEmpty(json)) return new Dictionary<string, object>();
            object obj = CreateSerializer().DeserializeObject(json);
            Dictionary<string, object> dict = obj as Dictionary<string, object>;
            if (dict == null) return new Dictionary<string, object>();
            return dict;
        }

        public static string GetStr(Dictionary<string, object> d, string key, string defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            return Convert.ToString(d[key], CultureInfo.InvariantCulture);
        }

        public static int GetInt(Dictionary<string, object> d, string key, int defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            int val;
            if (int.TryParse(Convert.ToString(d[key], CultureInfo.InvariantCulture), out val)) return val;
            double dval;
            if (double.TryParse(Convert.ToString(d[key], CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out dval))
                return (int)Math.Round(dval);
            return defVal;
        }

        public static double GetDouble(Dictionary<string, object> d, string key, double defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            double val;
            if (double.TryParse(Convert.ToString(d[key], CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out val))
                return val;
            return defVal;
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            if (d[key] is bool) return (bool)d[key];
            string s = Convert.ToString(d[key], CultureInfo.InvariantCulture).Trim().ToLowerInvariant();
            if (s == "true" || s == "1") return true;
            if (s == "false" || s == "0") return false;
            return defVal;
        }

        public static List<object> GetList(Dictionary<string, object> d, string key)
        {
            List<object> res = new List<object>();
            if (d == null || !d.ContainsKey(key) || d[key] == null) return res;
            IEnumerable arr = d[key] as IEnumerable;
            if (arr != null && !(d[key] is string))
            {
                foreach (object item in arr) res.Add(item);
            }
            return res;
        }

        public static List<string> GetStrList(Dictionary<string, object> d, string key)
        {
            List<string> res = new List<string>();
            List<object> raw = GetList(d, key);
            foreach (object item in raw)
            {
                if (item != null)
                {
                    string s = Convert.ToString(item, CultureInfo.InvariantCulture).Trim();
                    if (s.Length > 0) res.Add(s);
                }
            }
            return res;
        }
    }
}
