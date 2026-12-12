# Account email delivery timeout

When the SMTP server stalls, OpenWish cancels the actual delivery after one
minute and waits for the connection to close before trying the next account
email. Confirmation and password-reset requests keep the existing quota and
response behavior.
