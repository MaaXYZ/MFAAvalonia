using MailKit.Net.Smtp;
using MailKit.Security;
using MFAAvalonia.Extensions;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using MFAAvalonia.Helper;
using MimeKit;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Helper;

public static partial class ExternalNotificationHelper
{
    #region 总调用入口

    public async static Task ExternalNotificationAsync(string message, CancellationToken cancellationToken = default)
    {
        var enabledProviders = ExternalNotificationSettingsUserControlModel.EnabledExternalNotificationProviderList;

        foreach (var enabledProvider in enabledProviders)
        {
            switch (enabledProvider)
            {
                case Key.DingTalkKey:
                    await DingTalk.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.DingTalkToken,
                        Instances.ExternalNotificationSettingsUserControlModel.DingTalkSecret, message,
                        cancellationToken
                    );
                    break;
                case Key.EmailKey:
                    await Email.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.EmailAccount,
                        Instances.ExternalNotificationSettingsUserControlModel.EmailSecret, message,
                        cancellationToken
                    );
                    break;
                case Key.LarkKey:
                    await Lark.SendAsync(Instances.ExternalNotificationSettingsUserControlModel.LarkWebhookUrl,
                        Instances.ExternalNotificationSettingsUserControlModel.LarkId,
                        Instances.ExternalNotificationSettingsUserControlModel.LarkToken, message,
                        cancellationToken
                    );
                    break;
                case Key.WxPusherKey:
                    await WxPusher.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.WxPusherToken,
                        Instances.ExternalNotificationSettingsUserControlModel.WxPusherUid, message,
                        cancellationToken
                    );
                    break;
                case Key.TelegramKey:
                    await Telegram.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.TelegramBotToken,
                        Instances.ExternalNotificationSettingsUserControlModel.TelegramChatId, message,
                        cancellationToken
                    );
                    break;
                case Key.DiscordKey:
                    await Discord.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.DiscordChannelId,
                        Instances.ExternalNotificationSettingsUserControlModel.DiscordBotToken, message,
                        cancellationToken
                    );
                    break;
                case Key.DiscordWebhookKey:
                    await DiscordWebhook.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.DiscordWebhookName,
                        Instances.ExternalNotificationSettingsUserControlModel.DiscordWebhookUrl, message,
                        cancellationToken
                    );
                    break;
                case Key.SmtpKey:
                    await Smtp.SendAsync(Instances.ExternalNotificationSettingsUserControlModel.SmtpServer, Instances.ExternalNotificationSettingsUserControlModel.SmtpPort, Instances.ExternalNotificationSettingsUserControlModel.SmtpUseSsl,
                        Instances.ExternalNotificationSettingsUserControlModel.SmtpRequireAuthentication, Instances.ExternalNotificationSettingsUserControlModel.SmtpFrom, Instances.ExternalNotificationSettingsUserControlModel.SmtpTo,
                        Instances.ExternalNotificationSettingsUserControlModel.SmtpUser, Instances.ExternalNotificationSettingsUserControlModel.SmtpPassword, message, cancellationToken);
                    break;
                case Key.QmsgKey:
                    await QMsg.SendAsync(Instances.ExternalNotificationSettingsUserControlModel.QmsgServer,
                        Instances.ExternalNotificationSettingsUserControlModel.QmsgKey,
                        Instances.ExternalNotificationSettingsUserControlModel.QmsgUser,
                        Instances.ExternalNotificationSettingsUserControlModel.QmsgBot, message, cancellationToken);
                    break;
                case Key.ServerChanKey:
                    await ServerChan.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.ServerChanSendKey,
                        message,
                        cancellationToken
                    );
                    break;
                case Key.CustomWebhookKey:
                    await CustomWebhook.SendAsync(
                        Instances.ExternalNotificationSettingsUserControlModel.CustomWebhookUrl,
                        Instances.ExternalNotificationSettingsUserControlModel.CustomWebhookContentType,
                        Instances.ExternalNotificationSettingsUserControlModel.CustomWebhookPayloadTemplate,
                        message,
                        cancellationToken
                    );
                    break;
            }
        }
    }

    #endregion

    #region Keys

    public static class Key
    {
        public const string DingTalkKey = "DingTalk"; // 钉钉
        public const string EmailKey = "Email"; // 邮件
        public const string LarkKey = "Lark"; // 飞书
        public const string WxPusherKey = "WxPusher"; // 微信公众号
        public const string TelegramKey = "Telegram"; // 电报
        public const string DiscordKey = "Discord"; // Discord
        public const string DiscordWebhookKey = "DiscordWebhook"; // Discord Webhook
        public const string OneBotKey = "OneBot"; // OneBot
        public const string QmsgKey = "Qmsg"; // QMsg酱
        public const string SmtpKey = "SMTP"; // SMTP协议
        public const string ServerChanKey = "ServerChan"; // Server酱
        public const string CustomWebhookKey = "CustomWebhook"; // 通用Webhook

        public static readonly IReadOnlyList<string> AllKeys =
        [
            DingTalkKey,
            EmailKey,
            LarkKey,
            WxPusherKey,
            TelegramKey,
            DiscordKey,
            DiscordWebhookKey,
            SmtpKey,
            QmsgKey,
            ServerChanKey,
            CustomWebhookKey,
        ];
    }

    #endregion

}
