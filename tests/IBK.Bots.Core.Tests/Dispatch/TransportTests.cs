using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Telegram;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using TelegramUser = Telegram.Bot.Types.User;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// The border between Telegram and the platform (plan/07 §2). The translation is the whole of the transport's
/// judgement — what an update <i>is</i> — so it is tested on its own, with the payloads Telegram actually sends.
/// </summary>
public sealed class TransportTests
{
    [Fact]
    public void APlainMessageBecomesText()
    {
        IncomingUpdate update = Translate(Message(text: "12 мішків цементу"));

        Assert.Equal(IncomingKind.Text, update.Kind);
        Assert.Equal("12 мішків цементу", update.Text);
        Assert.Equal(500, update.ChatId);
        Assert.Equal(77, update.TelegramUserId);
        Assert.Equal("foreman", update.Username);
        Assert.Null(update.Command);
    }

    [Theory]
    [InlineData("/start", "start", null)]
    [InlineData("/start abc-123", "start", "abc-123")]
    [InlineData("/help@ibk_bot", "help", null)]
    [InlineData("/HELP", "help", null)]
    public void ASlashMessageBecomesACommand(string text, string name, string? argument)
    {
        IncomingUpdate update = Translate(Message(text: text));

        Assert.Equal(IncomingKind.Command, update.Kind);
        Assert.Equal(new IncomingCommand(name, argument), update.Command);
    }

    /// <summary>A caption that happens to start with a slash is still a caption: the photo is the message.</summary>
    [Fact]
    public void ACaptionIsNeverACommand()
    {
        IncomingUpdate update = Translate(Message(caption: "/24 цемент", photo: true));

        Assert.Equal(IncomingKind.Photo, update.Kind);
        Assert.Equal("/24 цемент", update.Text);
        Assert.Null(update.Command);
    }

    [Fact]
    public void OnlyTheLargestSizeOfAPhotoIsKept()
    {
        Message message = Message(photo: true);
        IncomingUpdate update = Translate(message);

        IncomingPhoto photo = Assert.Single(update.Photos);
        Assert.Equal("large", photo.FileId);
        Assert.Equal(1280, photo.Width);
    }

    [Theory]
    [InlineData("image/jpeg", "scan.jpg")]
    [InlineData(null, "scan.HEIC")]
    public void AnImageSentAsAFileIsAPhoto(string? mimeType, string fileName)
    {
        IncomingUpdate update = Translate(Message(document: new Document
        {
            FileId = "doc",
            FileUniqueId = "doc-unique",
            FileName = fileName,
            MimeType = mimeType,
            FileSize = 2048,
        }));

        Assert.Equal(IncomingKind.Photo, update.Kind);
        Assert.Equal("doc", Assert.Single(update.Photos).FileId);
        Assert.NotNull(update.Document);
    }

    [Fact]
    public void AnOrdinaryFileStaysADocument()
    {
        IncomingUpdate update = Translate(Message(document: new Document
        {
            FileId = "doc",
            FileUniqueId = "doc-unique",
            FileName = "invoice.pdf",
            MimeType = "application/pdf",
        }));

        Assert.Equal(IncomingKind.Document, update.Kind);
        Assert.Empty(update.Photos);
    }

    [Fact]
    public void ASharedContactCarriesThePhoneAndTheAccount()
    {
        IncomingUpdate update = Translate(Message(contact: new Contact
        {
            PhoneNumber = "+380501234567",
            FirstName = "Петро",
            UserId = 77,
        }));

        Assert.Equal(IncomingKind.Contact, update.Kind);
        Assert.Equal("+380501234567", update.Contact!.Phone);
        Assert.Equal(77, update.Contact.TelegramUserId);
    }

    /// <summary>
    /// A person chosen in Telegram's picker (the admin panel's 📇, 2026-10-06): the account and the name the picker
    /// showed, as a shared user — and nothing else, because Telegram hands a bot nobody's phone but the sender's.
    /// </summary>
    [Fact]
    public void APersonFromTelegramsPickerIsASharedUser()
    {
        IncomingUpdate update = Translate(Message(usersShared: new UsersShared
        {
            RequestId = 1,
            Users = [new SharedUser { UserId = 4242, FirstName = "Олег", LastName = "Новак", Username = "oleh" }],
        }));

        Assert.Equal(IncomingKind.SharedUser, update.Kind);
        IncomingSharedUser shared = Assert.Single(update.SharedUsers);
        Assert.Equal((4242L, "Олег", "Новак", "oleh"), (shared.TelegramUserId, shared.FirstName, shared.LastName, shared.Username));
        Assert.Null(update.Contact);
    }

    /// <summary>The keyboard that asks for a person: its first button opens the picker, for one person, with the name and username.</summary>
    [Fact]
    public void AKeyboardThatAsksForAPersonOpensThePickerOnItsFirstButton()
    {
        ReplyKeyboardMarkup markup = Assert.IsType<ReplyKeyboardMarkup>(OutgoingMarkup.Markup(new OutgoingMessage("who?")
        {
            ReplyKeyboard = new ReplyKeyboard([["📇 Обрати в Telegram"], ["◀️ Назад", "🏠 Меню"]]) { RequestUser = true },
        }));

        KeyboardButton first = markup.Keyboard.First().First();
        Assert.NotNull(first.RequestUsers);
        Assert.Equal(1, first.RequestUsers!.MaxQuantity);
        Assert.True(first.RequestUsers.RequestName);
        Assert.True(first.RequestUsers.RequestUsername);
        Assert.All(markup.Keyboard.Skip(1).SelectMany(static row => row), static button => Assert.Null(button.RequestUsers));
        Assert.NotEqual(new ReplyKeyboard([["📇 Обрати в Telegram"]]).Signature, new ReplyKeyboard([["📇 Обрати в Telegram"]]) { RequestUser = true }.Signature);
    }

    /// <summary>What a Mini App form sent back (<c>sendData</c>): the payload and the button that opened the page.</summary>
    [Fact]
    public void WhatAMiniAppFormSentBackIsWebAppData()
    {
        IncomingUpdate update = Translate(Message(webAppData: new WebAppData { Data = "{\"form\":\"person\",\"values\":{}}", ButtonText = "✏️ Ручний ввід" }));

        Assert.Equal(IncomingKind.WebAppData, update.Kind);
        Assert.NotNull(update.WebAppData);
        Assert.Equal(("{\"form\":\"person\",\"values\":{}}", "✏️ Ручний ввід"), (update.WebAppData.Data, update.WebAppData.ButtonText));
        Assert.Null(update.Text);
    }

    /// <summary>A bottom-keyboard button that opens a page of the Mini App: Telegram's web_app button, with the URL; the rest stay plain.</summary>
    [Fact]
    public void AKeyboardButtonThatOpensTheMiniAppCarriesItsUrl()
    {
        ReplyKeyboardMarkup markup = Assert.IsType<ReplyKeyboardMarkup>(OutgoingMarkup.Markup(new OutgoingMessage("form?")
        {
            ReplyKeyboard = new ReplyKeyboard([["📇 Обрати в Telegram"], ["✏️ Ручний ввід"], ["◀️ Назад", "🏠 Меню"]])
            {
                RequestUser = true,
                WebApps = new Dictionary<string, string>(StringComparer.Ordinal) { ["✏️ Ручний ввід"] = "https://bot.test/app/admin/person" },
            },
        }));

        KeyboardButton form = markup.Keyboard.ElementAt(1).First();
        Assert.Equal("https://bot.test/app/admin/person", form.WebApp?.Url);
        Assert.NotNull(markup.Keyboard.First().First().RequestUsers);
        Assert.All(markup.Keyboard.Skip(2).SelectMany(static row => row), static button => Assert.Null(button.WebApp));
        Assert.NotEqual(
            new ReplyKeyboard([["✏️ Ручний ввід"]]).Signature,
            new ReplyKeyboard([["✏️ Ручний ввід"]]) { WebApps = new Dictionary<string, string>(StringComparer.Ordinal) { ["✏️ Ручний ввід"] = "https://bot.test/app/admin/person" } }.Signature);
    }

    [Fact]
    public void AButtonPressCarriesItsQueryAndTheMessageItSitsUnder()
    {
        Update raw = new()
        {
            Id = 11,
            CallbackQuery = new CallbackQuery
            {
                Id = "query-1",
                Data = "ex:ok:17",
                From = Sender(),
                Message = Message(text: "картка"),
            },
        };

        IncomingUpdate update = UpdateTranslator.Translate("main", raw)!;
        Assert.Equal(IncomingKind.Callback, update.Kind);
        Assert.Equal("query-1", update.Callback!.Id);
        Assert.Equal("ex:ok:17", update.Callback.Data);
        Assert.Equal(500, update.ChatId);
    }

    /// <summary>An update with nothing the platform acts on is not an update; the loop counts it and moves on.</summary>
    [Fact]
    public void AnUpdateWithoutAMessageOrAPressIsNotTranslated() =>
        Assert.Null(UpdateTranslator.Translate("main", new Update { Id = 5 }));

    [Fact]
    public void AnEditIsMarkedAsOne()
    {
        IncomingUpdate update = UpdateTranslator.Translate("main", new Update { Id = 9, EditedMessage = Message(text: "виправлено") })!;

        Assert.True(update.IsEdited);
        Assert.Equal("виправлено", update.Text);
    }

    /// <summary>The platform asks Telegram for these and nothing else (plan/07 §4).</summary>
    [Fact]
    public void OnlyThreeUpdateTypesAreEverAskedFor() =>
        Assert.Equal(
            [UpdateType.Message, UpdateType.CallbackQuery, UpdateType.EditedMessage],
            UpdateTranslator.AllowedUpdates);

    private static IncomingUpdate Translate(Message message) =>
        UpdateTranslator.Translate("main", new Update { Id = 42, Message = message })!;

    private static TelegramUser Sender() => new() { Id = 77, Username = "foreman", LanguageCode = "uk", FirstName = "Петро" };

    private static Message Message(string? text = null, string? caption = null, bool photo = false, Document? document = null, Contact? contact = null, UsersShared? usersShared = null, WebAppData? webAppData = null) =>
        new()
        {
            Id = 3,
            Date = new DateTime(2026, 9, 17, 8, 0, 0, DateTimeKind.Utc),
            Chat = new Chat { Id = 500, Type = ChatType.Private },
            From = Sender(),
            Text = text,
            Caption = caption,
            Photo = photo
                ? [
                    new PhotoSize { FileId = "small", FileUniqueId = "small-u", Width = 90, Height = 60 },
                    new PhotoSize { FileId = "large", FileUniqueId = "large-u", Width = 1280, Height = 960, FileSize = 120_000 },
                  ]
                : null,
            Document = document,
            Contact = contact,
            UsersShared = usersShared,
            WebAppData = webAppData,
        };
}
