# MetroPinry 📌

A native, unofficial Windows Phone 8.1 client for [Pinry](https://github.com/pinry/pinry), built with C# and XAML. Designed with a strict focus on the authentic Metro UI design language and optimized for the hardware constraints of retro Windows Phone devices.

## Screenshots

<table>
  <tr>
    <td align="center">
      <img width="230" alt="wp_ss_20261101_0001" src="https://github.com/user-attachments/assets/1ef216e3-5c2a-43df-a10d-79e4db6ec135" />
    </td>
    <td align="center">
      <img width="230" alt="wp_ss_20261101_0002" src="https://github.com/user-attachments/assets/f87ba541-ff0d-4a1d-b769-ded97fa5a483" />
    </td>
    <td align="center">
      <img width="230" alt="wp_ss_20261101_0004" src="https://github.com/user-attachments/assets/6a00fffe-a80c-4802-8701-eae74adab963" />
    </td>
  </tr>
  <tr>
    <td align="center">
      <img width="230" alt="wp_ss_20261101_0003" src="https://github.com/user-attachments/assets/6eeb9f4e-b622-45ec-9277-b50345b6ff6c" />
    </td>
    <td align="center">
      <img width="230" alt="wp_ss_20261101_0006" src="https://github.com/user-attachments/assets/56549236-48d6-47bb-814a-cf0baeab4d09" />
    </td>
    <td></td> <!-- Пустая ячейка для симметрии сетки -->
  </tr>
</table>

## Requirements

- A Windows Phone 8.1 device (developer-unlocked) or Windows Phone 8.1 Emulator.
- A running instance of the Pinry server (accessible via HTTP/HTTPS).
- Visual Studio 2015 (if building from source).

## HTTPS / TLS Compatibility (Windows Phone 8.1)

Windows Phone 8.1 does not support TLS 1.3 or certain modern cipher suites (such as `CHACHA20`). If your self-hosted Pinry instance runs behind Nginx over HTTPS and the app fails to connect, enable TLS 1.2 with legacy-compatible ciphers in your server block:

```nginx
ssl_protocols TLSv1.2 TLSv1.3;
ssl_ciphers 'ECDHE-ECDSA-AES128-GCM-SHA256:ECDHE-RSA-AES128-GCM-SHA256:ECDHE-ECDSA-AES256-GCM-SHA384:ECDHE-RSA-AES256-GCM-SHA384:ECDHE-RSA-AES128-SHA256:ECDHE-RSA-AES256-SHA384:ECDHE-RSA-AES128-SHA:ECDHE-RSA-AES256-SHA:AES128-SHA256:AES256-SHA256:AES128-SHA:AES256-SHA';
ssl_prefer_server_ciphers on;
```

The client also automatically follows `http://` → `https://` redirects and preserves `csrftoken` cookies during login and registration.

## Installation (Sideloading)

Since the Windows Phone Store is closed, you will need to sideload the application:

1. Download the latest `.xap` or `.appx` package from the [Releases](../../releases) tab.
2. Ensure your Windows Phone is developer-unlocked.
3. Connect your phone to your PC via USB.
4. Deploy the app using the **Windows Phone Application Deployment Tool** (included in the WP8.1 SDK) or an alternative tool like **WPV XAP Deployer**.

## Built With

- **C# / XAML** (Silverlight 8.1)
- **Newtonsoft.Json** - For API payload serialization.

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.
