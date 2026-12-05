Any programs that you want to send mail to Huherko FakeSMTP need to be configured so that they send mail via SMTP to the host/address and port number where Huherko FakeSMTP is running.


Look for the following options in your program/platform
|Option|Value |
|-|-|
|SMTP hostname |`localhost` if client is on same machine as Huherko FakeSMTP<br/>or the DNS name of the machine where Huherko FakeSMTP is running e.g. `mymachine.mydomain`.|
| SMTP port number | `25` (or the port you have chosen for SMTP server in Huherko FakeSMTP) | 
| SSL/TLS, Secure connection, Encryption | `Off` or `Not required` etc<br><br>TLS is supported by Huherko FakeSMTP if your client insists, but must be turned on. See configuration section. |
| Authentication | `Off`.<br><br>See below.
| Username/Password | Empty<br><br>Authentication is not required, but by default will be accepted with any credentials if your client insists on this (can be turned off using the `Allow any credentials` (SMTP) option). Alternatively you can turn on the `Require Authentication` (SMTP) option in the Huherko FakeSMTP options and set up a user in the `Users` section, then use the username password you set up here.

This is valid for the default configuration for Huherko FakeSMTP. [See configuration information](Configuration.md) for information on how to check and change this including how to enable SSL/TLS.
