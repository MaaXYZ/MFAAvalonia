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
    #region 邮箱通知

    public static class Email
    {
        public async static Task SendAsync(string email, string password, string info, CancellationToken cancellationToken = default)
        {
            try
            {
                var smtpConfig = GetSmtpConfigByEmail(email);
                using var client = new SmtpClient();
                var mail = CreateEmailMessage(email, info);

                await client.ConnectAsync(
                    smtpConfig.Host,
                    smtpConfig.Port,
                    smtpConfig.UseSSL ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.Auto,
                    cancellationToken
                );

                await client.AuthenticateAsync(email, password, cancellationToken);
                await client.SendAsync(mail, cancellationToken);
                await client.DisconnectAsync(true, cancellationToken);

                LoggerHelper.Info("邮件发送成功");
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("邮件发送操作已取消");
            }
            catch (AuthenticationException ex)
            {
                LoggerHelper.Error($"邮件认证失败: {ex.Message}");
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"邮件发送错误: {ex.Message}");
            }
        }

        private static MimeMessage CreateEmailMessage(string email, string info)
        {
            var mail = new MimeMessage();
            // 使用 Parse 方法支持 "显示名称" <邮箱地址> 格式
            mail.From.Add(MailboxAddress.Parse(email));
            mail.To.Add(MailboxAddress.Parse(email));
            mail.Subject = info;
            mail.Body = new TextPart(MimeKit.Text.TextFormat.Plain)
            {
                Text = info
            };
            return mail;
        }

        private static (string Host, int Port, bool UseSSL, string Notes) GetSmtpConfigByEmail(string email)
        {
            if (!email.Contains('@') || email.Split('@').Length != 2)
                throw new ArgumentException("无效的邮箱地址格式");

            var domain = email.Split('@')[1].ToLower().Trim();
            var configs = new Dictionary<string, (string Host, int Port, bool UseSSL, string Notes)>
            {
                ["qq.com"] = ("smtp.qq.com", 465, true, "需使用授权码"),
                ["163.com"] = ("smtp.163.com", 994, true, "推荐使用SSL"),
                // ... 其他邮箱配置保持不变
            };

            return configs.TryGetValue(domain, out var config)
                ? HandleSpecialCases(domain, config)
                : throw new Exception("不支持的邮箱服务");
        }

        private static (string Host, int Port, bool UseSSL, string Notes) HandleSpecialCases(
            string domain,
            (string Host, int Port, bool UseSSL, string Notes) config)
        {
            // 处理特殊域名逻辑
            if (domain.EndsWith(".edu.cn")) return (config.Host.Replace("[DOMAIN]", domain), 25, false, "教育邮箱");
            if (domain.EndsWith(".gov.cn")) return (config.Host.Replace("[DOMAIN]", domain), 25, false, "政府邮箱");
            return config;
        }
    }

    #endregion

    #region SMTP通知

    public static class Smtp
    {
        public async static Task<bool> SendAsync(
            string host,
            string port,
            bool useSSL,
            bool requireLogin,
            string fromAddress,
            string toAddress,
            string username = "",
            string password = "",
            string info = "",
            CancellationToken cancellationToken = default)
        {
            try
            {
                using var client = new SmtpClient();
                var secureOptions = useSSL ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable;

                // 连接服务器（支持超时取消）
                await client.ConnectAsync(host, Convert.ToInt32(port), secureOptions, cancellationToken);

                // 认证逻辑（根据是否需要登录）
                if (requireLogin)
                {
                    ValidateCredentials(username, password);
                    await client.AuthenticateAsync(
                        new NetworkCredential(username, password),
                        cancellationToken
                    );
                }

                // 构建邮件消息
                var message = new MimeMessage();
                // 使用 Parse 方法支持 "显示名称" <邮箱地址> 格式
                message.From.Add(MailboxAddress.Parse(fromAddress));
                message.To.Add(MailboxAddress.Parse(toAddress));
                message.Subject = info;
                message.Body = new TextPart("plain")
                {
                    Text = info
                };

                // 发送操作（支持发送过程取消）
                await client.SendAsync(message, cancellationToken);
                await client.DisconnectAsync(true, cancellationToken);

                LoggerHelper.Info("SMTP邮件发送成功");
                return true;
            }
            catch (OperationCanceledException)
            {
                LoggerHelper.Warning("SMTP邮件发送已取消");
                return false;
            }
            catch (AuthenticationException ex)
            {
                LoggerHelper.Error($"SMTP认证失败: {ex.Message}");
                return false;
            }
            catch (SmtpProtocolException ex)
            {
                LoggerHelper.Error($"SMTP协议错误: {ex.Message}");
                return false;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"SMTP未知错误: {ex.Message}");
                return false;
            }
        }

        private static void ValidateCredentials(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                throw new ArgumentException("需要登录认证时用户名和密码不能为空");
            }
        }
    }

    #endregion
}
