using MimeKit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.ApiModel
{
	public class MimeEntityVisitor
	{
		public static void Visit(MimeEntity entity, Action<MimeEntity> action)
		{
			VisitWithResults<DBNull>(entity, (node, parentResult) => { action(node); return DBNull.Value; });
		}

		/// <summary>
		/// R3-002: the API shows at most this many levels of nested MIME parts. The JSON serializer allows 32 levels of objects and every
		/// part uses two (the part and its ChildParts list), so a hostile message with hundreds of nested levels used to turn the message
		/// detail request into HTTP 500. Deeper parts are not summarized; the raw message stays downloadable.
		/// </summary>
		public const int MaxSummaryDepth = 12;

		public static T VisitWithResults<T>(MimeEntity entity, Func<MimeEntity, T, T> action)
		{
			return VisitWithResults<T>(entity, default(T), action, int.MaxValue, 0);
		}

		/// <summary>Like <see cref="VisitWithResults{T}(MimeEntity, Func{MimeEntity, T, T})"/> but never descends below <paramref name="maxDepth"/> levels.</summary>
		public static T VisitWithResults<T>(MimeEntity entity, Func<MimeEntity, T, T> action, int maxDepth)
		{
			return VisitWithResults<T>(entity, default(T), action, maxDepth, 0);
		}

		/// <summary>True when the entity tree is deeper than <paramref name="maxDepth"/> levels (the walk itself is iterative-safe up to the parser limit).</summary>
		public static bool IsDeeperThan(MimeEntity entity, int maxDepth) => Depth(entity, 0, maxDepth) > maxDepth;

		private static int Depth(MimeEntity entity, int level, int stopAfter)
		{
			if (level > stopAfter)
			{
				return level;
			}

			int deepest = level + 1;
			if (entity is Multipart multipart)
			{
				foreach (MimeEntity child in multipart)
				{
					deepest = Math.Max(deepest, Depth(child, level + 1, stopAfter));
				}
			}
			else if (entity is MimeKit.MessagePart rfc822 && rfc822.Message?.Body != null)
			{
				deepest = Math.Max(deepest, Depth(rfc822.Message.Body, level + 1, stopAfter));
			}

			return deepest;
		}

		private static T VisitWithResults<T>(MimeEntity entity, T parentResult, Func<MimeEntity, T, T> action, int maxDepth, int level)
		{
			T result = action(entity, parentResult);
			if (level + 1 >= maxDepth)
			{
				return result;
			}

			if (entity is Multipart multipart)
			{
				foreach (MimeEntity childEntity in multipart)
				{
					VisitWithResults(childEntity, result, action, maxDepth, level + 1);
				}
			}
			else if (entity is MimeKit.MessagePart rfc822 && rfc822.Message?.Body != null)
			{
				VisitWithResults(rfc822.Message.Body, result, action, maxDepth, level + 1);
			}

			return result;
		}
	}
}
