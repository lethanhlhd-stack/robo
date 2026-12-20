using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace TramMa
{
    // Kept for reading and saving conversations created by older versions of Robo.
    public sealed class LegacyDocumentCitation
    {
        public string Id { get; set; }
        public string Path { get; set; }
        public int Page { get; set; }
        public string Excerpt { get; set; }
    }

    public sealed class SavedChat
    {
        public string Id { get; set; }
        public string WorkspaceRoot { get; set; }
        public string LastAppliedPath { get; set; }
        public int Revision { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public List<ChatLine> Lines { get; set; }
        public List<Message> ModelHistory { get; set; }
        public List<ChatOperation> Operations { get; set; }
        public List<string> WebLinks { get; set; }

        public SavedChat()
        {
            Id = Guid.NewGuid().ToString("N");
            Lines = new List<ChatLine>();
            ModelHistory = new List<Message>();
            Operations = new List<ChatOperation>();
            WebLinks = new List<string>();
        }
    }

    public sealed class ChatLine
    {
        public string Label { get; set; }
        public string Text { get; set; }
        public int Color { get; set; }
        public List<LegacyDocumentCitation> DocumentSources { get; set; }
    }

    public sealed class ChatOperation
    {
        public DateTime TimeUtc { get; set; }
        public string Text { get; set; }
        public bool HasError { get; set; }
    }

    internal sealed class ConversationStore
    {
        readonly string primary, portable;
        readonly string[] directories;
        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }; }

        public ConversationStore(string primary, string portable = null)
        {
            this.primary = primary;
            this.portable = portable;
            directories = new[] { primary, portable }.Where(path => path != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public List<SavedChat> List()
        {
            var chats = new Dictionary<string, SavedChat>(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in directories)
            {
                try
                {
                    if (!Directory.Exists(directory)) continue;
                    foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                    {
                        var chat = Read(file);
                        if (chat == null) continue;
                        SavedChat previous;
                        if (!chats.TryGetValue(chat.Id, out previous) || Newer(chat, previous))
                            chats[chat.Id] = chat;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return chats.Values.OrderByDescending(chat => chat.UpdatedUtc).ToList();
        }

        static bool Newer(SavedChat left, SavedChat right)
        {
            return left.Revision > right.Revision || (left.Revision == right.Revision && left.UpdatedUtc > right.UpdatedUtc);
        }

        static SavedChat Read(string file)
        {
            Guid id;
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out id)) return null;
            try
            {
                var chat = Json().Deserialize<SavedChat>(File.ReadAllText(file));
                if (chat == null || !String.Equals(chat.Id, id.ToString("N"), StringComparison.OrdinalIgnoreCase)) return null;
                chat.Lines = chat.Lines ?? new List<ChatLine>();
                chat.ModelHistory = chat.ModelHistory ?? new List<Message>();
                chat.Operations = chat.Operations ?? new List<ChatOperation>();
                chat.WebLinks = chat.WebLinks ?? new List<string>();
                return chat;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public void Save(SavedChat chat)
        {
            string previousId = chat.Id;
            int previousRevision = chat.Revision;
            var previousUpdate = chat.UpdatedUtc;
            using (var mutex = LockConversation(previousId))
            {
                try
                {
                    var saved = directories
                        .Select(path => Read(Path.Combine(path, previousId + ".json")))
                        .Where(item => item != null).OrderByDescending(item => item.Revision).FirstOrDefault();
                    if (saved == null && chat.Revision > 0)
                        throw new IOException("Cuộc trò chuyện đã lưu không còn đọc được. Hãy mở cuộc trò chuyện mới để tiếp tục lưu lịch sử.");
                    if (saved != null && saved.Revision > chat.Revision)
                    {
                        chat.Id = Guid.NewGuid().ToString("N");
                        chat.Revision = 0;
                    }
                    chat.Revision++;
                    chat.UpdatedUtc = DateTime.UtcNow;
                    string json = Json().Serialize(chat);
                    try { Write(primary, chat.Id, json); }
                    catch (Exception ex)
                    {
                        if (portable == null || !(ex is IOException || ex is UnauthorizedAccessException)) throw;
                        Write(portable, chat.Id, json);
                    }
                }
                catch
                {
                    chat.Id = previousId;
                    chat.Revision = previousRevision;
                    chat.UpdatedUtc = previousUpdate;
                    throw;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        public void Delete(string id)
        {
            using (var mutex = LockConversation(id))
            {
                try
                {
                    foreach (var directory in directories)
                    {
                        try { File.Delete(Path.Combine(directory, id + ".json")); }
                        catch (DirectoryNotFoundException) { }
                    }
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static Mutex LockConversation(string id)
        {
            Guid key;
            if (!Guid.TryParseExact(id, "N", out key)) throw new IOException("Mã cuộc trò chuyện không hợp lệ.");
            var mutex = new Mutex(false, @"Local\RoboChat-" + key.ToString("N"));
            try
            {
                if (mutex.WaitOne(TimeSpan.FromSeconds(1))) return mutex;
                throw new IOException("Một cửa sổ Robo khác đang cập nhật lịch sử. Hãy thử lại.");
            }
            catch (AbandonedMutexException) { return mutex; }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }

        static void Write(string directory, string id, string json)
        {
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            string path = Path.Combine(directory, id + ".json");
            try
            {
                File.WriteAllText(temp, json);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
