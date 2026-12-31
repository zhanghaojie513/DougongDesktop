#import <Foundation/Foundation.h>
#import <UserNotifications/UserNotifications.h>

typedef void (*DGReply)(long long token, int value);

static void dg_send(DGReply reply, long long token, int value) {
    if (reply) reply(token, value);
}

static BOOL dg_has_bundle(void) {
    NSString *bid = [[NSBundle mainBundle] bundleIdentifier];
    return bid != nil && bid.length > 0;
}

static void dg_query_status(long long token, DGReply reply) {
    [[UNUserNotificationCenter currentNotificationCenter] getNotificationSettingsWithCompletionHandler:^(UNNotificationSettings *settings) {
        @autoreleasepool {
            @try { dg_send(reply, token, settings ? (int)settings.authorizationStatus : -1); }
            @catch (NSException *ex) { (void)ex; dg_send(reply, token, -1); }
        }
    }];
}

void dg_permission(long long token, int request, DGReply reply) {
    @autoreleasepool {
        @try {
            if (!dg_has_bundle()) { dg_send(reply, token, -1); return; }
            if (!request) { dg_query_status(token, reply); return; }
            UNAuthorizationOptions opts = UNAuthorizationOptionAlert | UNAuthorizationOptionSound;
            [[UNUserNotificationCenter currentNotificationCenter] requestAuthorizationWithOptions:opts completionHandler:^(BOOL granted, NSError *error) {
                (void)granted;
                @autoreleasepool {
                    @try {
                        if (error) {
                            BOOL denied = [error.domain isEqualToString:UNErrorDomain] &&
                                error.code == UNErrorCodeNotificationsNotAllowed;
                            dg_send(reply, token, denied ? (int)UNAuthorizationStatusDenied : -1);
                            return;
                        }
                        dg_query_status(token, reply);
                    } @catch (NSException *ex) { (void)ex; dg_send(reply, token, -1); }
                }
            }];
        } @catch (NSException *ex) { (void)ex; dg_send(reply, token, -1); }
    }
}

void dg_notify(long long token, const char* idText, const char* title, const char* body, DGReply reply) {
    @autoreleasepool {
        @try {
            if (!dg_has_bundle()) { dg_send(reply, token, 0); return; }
            UNMutableNotificationContent *content = [[UNMutableNotificationContent alloc] init];
            content.title = [NSString stringWithUTF8String:title] ?: @"";
            content.body = [NSString stringWithUTF8String:body] ?: @"";
            content.sound = [UNNotificationSound defaultSound];
            NSString *nid = [NSString stringWithUTF8String:idText] ?: @"";
            UNNotificationRequest *req = [UNNotificationRequest requestWithIdentifier:nid content:content trigger:nil];
            [[UNUserNotificationCenter currentNotificationCenter] addNotificationRequest:req withCompletionHandler:^(NSError *error) {
                @autoreleasepool { dg_send(reply, token, error == nil ? 1 : 0); }
            }];
        } @catch (NSException *ex) { (void)ex; dg_send(reply, token, 0); }
    }
}
