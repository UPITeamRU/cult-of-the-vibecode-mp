using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace COTL_MP_Steam.Api;

internal static class SaveRemap
{
	private sealed class ReferenceComparer : IEqualityComparer<object>
	{
		public new bool Equals(object a, object b)
		{
			return a == b;
		}

		public int GetHashCode(object o)
		{
			return RuntimeHelpers.GetHashCode(o);
		}
	}

	private const int CustomIdStart = 5000;

	private const int MaxDepth = 64;

	private static IReadOnlyDictionary<string, Dictionary<int, int>> _maps;

	private static HashSet<object> _visited;

	private static int _changed;

	public static int Apply(object root, IReadOnlyDictionary<string, Dictionary<int, int>> maps)
	{
		if (root == null || maps == null || maps.Count == 0)
		{
			return 0;
		}
		_maps = maps;
		_visited = new HashSet<object>(new ReferenceComparer());
		_changed = 0;
		try
		{
			Walk(root, 0);
		}
		finally
		{
			_visited = null;
			_maps = null;
		}
		return _changed;
	}

	private static bool TryRemap(Type enumType, object value, out object mapped)
	{
		mapped = null;
		if (!enumType.IsEnum || Enum.GetUnderlyingType(enumType) != typeof(int))
		{
			return false;
		}
		int num = Convert.ToInt32(value);
		if (num < 5000)
		{
			return false;
		}
		if (!_maps.TryGetValue(enumType.Name, out var value2) || !value2.TryGetValue(num, out var value3) || value3 == num)
		{
			return false;
		}
		mapped = Enum.ToObject(enumType, value3);
		return true;
	}

	private static bool IsLeaf(Type type)
	{
		if (!type.IsPrimitive && !type.IsEnum && !(type == typeof(string)) && !(type == typeof(decimal)) && !(type == typeof(DateTime)) && !(type == typeof(TimeSpan)) && !(type == typeof(Guid)) && !typeof(Delegate).IsAssignableFrom(type) && !typeof(Type).IsAssignableFrom(type))
		{
			return typeof(UnityEngine.Object).IsAssignableFrom(type);
		}
		return true;
	}

	private static void Walk(object value, int depth)
	{
		if (value == null || depth > 64)
		{
			return;
		}
		Type type = value.GetType();
		if (IsLeaf(type) || (!type.IsValueType && !_visited.Add(value)))
		{
			return;
		}
		if (!(value is Array array))
		{
			if (!(value is IDictionary dictionary))
			{
				if (value is IList list)
				{
					WalkList(list, depth);
					return;
				}
				Type type2 = type;
				while (type2 != null && type2 != typeof(object))
				{
					FieldInfo[] fields = type2.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
					foreach (FieldInfo fieldInfo in fields)
					{
						if (fieldInfo.IsStatic || fieldInfo.IsLiteral)
						{
							continue;
						}
						object value2;
						try
						{
							value2 = fieldInfo.GetValue(value);
						}
						catch
						{
							continue;
						}
						if (value2 == null)
						{
							continue;
						}
						if (fieldInfo.FieldType.IsEnum)
						{
							if (TryRemap(fieldInfo.FieldType, value2, out var mapped))
							{
								fieldInfo.SetValue(value, mapped);
								_changed++;
							}
						}
						else
						{
							if (IsLeaf(fieldInfo.FieldType) && !fieldInfo.FieldType.IsValueType)
							{
								continue;
							}
							if (fieldInfo.FieldType.IsValueType && !fieldInfo.FieldType.IsPrimitive)
							{
								Walk(value2, depth + 1);
								try
								{
									fieldInfo.SetValue(value, value2);
								}
								catch
								{
								}
							}
							else
							{
								Walk(value2, depth + 1);
							}
						}
					}
					type2 = type2.BaseType;
				}
			}
			else
			{
				WalkDictionary(dictionary, depth);
			}
		}
		else
		{
			WalkArray(array, depth);
		}
	}

	private static void WalkArray(Array array, int depth)
	{
		Type elementType = array.GetType().GetElementType();
		if (elementType == null)
		{
			return;
		}
		if (elementType.IsEnum)
		{
			for (int i = 0; i < array.Length; i++)
			{
				if (TryRemap(elementType, array.GetValue(i), out var mapped))
				{
					array.SetValue(mapped, i);
					_changed++;
				}
			}
		}
		else
		{
			if (IsLeaf(elementType))
			{
				return;
			}
			for (int j = 0; j < array.Length; j++)
			{
				object value = array.GetValue(j);
				Walk(value, depth + 1);
				if (elementType.IsValueType)
				{
					array.SetValue(value, j);
				}
			}
		}
	}

	private static void WalkList(IList list, int depth)
	{
		Type type = list.GetType();
		Type type2 = (type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object));
		if (type2.IsEnum)
		{
			for (int i = 0; i < list.Count; i++)
			{
				if (TryRemap(type2, list[i], out var mapped))
				{
					list[i] = mapped;
					_changed++;
				}
			}
		}
		else
		{
			if (IsLeaf(type2) && type2 != typeof(object))
			{
				return;
			}
			for (int j = 0; j < list.Count; j++)
			{
				object value = list[j];
				Walk(value, depth + 1);
				if (type2.IsValueType)
				{
					list[j] = value;
				}
			}
		}
	}

	private static void WalkDictionary(IDictionary dictionary, int depth)
	{
		Type type = dictionary.GetType();
		Type[] array = (type.IsGenericType ? type.GetGenericArguments() : new Type[2]
		{
			typeof(object),
			typeof(object)
		});
		Type type2 = array[0];
		Type type3 = array[1];
		List<DictionaryEntry> list = new List<DictionaryEntry>();
		foreach (DictionaryEntry item in dictionary)
		{
			list.Add(item);
		}
		bool flag = false;
		List<KeyValuePair<object, object>> list2 = new List<KeyValuePair<object, object>>(list.Count);
		foreach (DictionaryEntry item2 in list)
		{
			object obj = item2.Key;
			object obj2 = item2.Value;
			if (type2.IsEnum && TryRemap(type2, obj, out var mapped))
			{
				obj = mapped;
				flag = true;
				_changed++;
			}
			if (obj2 != null)
			{
				if (type3.IsEnum)
				{
					if (TryRemap(type3, obj2, out var mapped2))
					{
						obj2 = mapped2;
						flag = true;
						_changed++;
					}
				}
				else if (!IsLeaf(obj2.GetType()))
				{
					Walk(obj2, depth + 1);
					if (type3.IsValueType)
					{
						flag = true;
					}
				}
			}
			list2.Add(new KeyValuePair<object, object>(obj, obj2));
		}
		if (!flag)
		{
			return;
		}
		dictionary.Clear();
		foreach (KeyValuePair<object, object> item3 in list2)
		{
			if (!dictionary.Contains(item3.Key))
			{
				dictionary.Add(item3.Key, item3.Value);
			}
		}
	}
}
