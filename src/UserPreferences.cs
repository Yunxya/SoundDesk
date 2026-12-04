using System;
using System.IO;
using System.Xml;

namespace SoundDesk
{
    internal sealed class UserPreferences
    {
        readonly string folder;
        readonly string file;

        internal bool Dark { get; private set; }
        internal bool GuideSeen { get; private set; }

        internal UserPreferences(string folder)
        {
            this.folder = Path.GetFullPath(folder);
            file = Path.Combine(this.folder, "settings.xml");
            var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 8192 };
            try
            {
                var document = new XmlDocument { XmlResolver = null };
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = XmlReader.Create(stream, options)) document.Load(reader);
                var root = document.DocumentElement;
                if (root == null || root.Name != "sounddesk-settings") return;
                Dark = String.Equals(root.GetAttribute("theme"), "dark", StringComparison.OrdinalIgnoreCase);
                bool seen;
                GuideSeen = Boolean.TryParse(root.GetAttribute("guideSeen"), out seen) && seen;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (XmlException) { }
        }

        internal void SetDark(bool value)
        {
            if (Dark != value) Save(value, GuideSeen);
        }

        internal void MarkGuideSeen()
        {
            if (!GuideSeen) Save(Dark, true);
        }

        void Save(bool dark, bool guideSeen)
        {
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, "settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var writer = XmlWriter.Create(temp, new XmlWriterSettings { Indent = true }))
                {
                    writer.WriteStartElement("sounddesk-settings");
                    writer.WriteAttributeString("theme", dark ? "dark" : "light");
                    writer.WriteAttributeString("guideSeen", XmlConvert.ToString(guideSeen));
                    writer.WriteEndElement();
                }
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
                Dark = dark;
                GuideSeen = guideSeen;
            }
            finally { File.Delete(temp); }
        }
    }
}
