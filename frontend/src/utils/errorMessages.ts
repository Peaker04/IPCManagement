const NETWORK_CONNECTION_MESSAGE =
  'Không thể kết nối đến máy chủ. Vui lòng kiểm tra mạng hoặc trạng thái máy chủ rồi thử lại.';

/** Maps HTTP failure status codes without a JSON body to actionable Vietnamese copy. */
export function resolveHttpErrorMessage(status: number): string {
  switch (status) {
    case 502:
      return 'Máy chủ xử lý tạm thời không phản hồi (HTTP 502). Vui lòng đợi giây lát rồi thử lại.';
    case 503:
      return 'Dịch vụ hệ thống đang khởi động lại hoặc tạm gián đoạn (HTTP 503). Vui lòng thử lại sau ít giây.';
    case 504:
      return 'Máy chủ đang khởi động lại hoặc hết thời gian chờ phản hồi (HTTP 504). Vui lòng đợi vài giây rồi thử lại.';
    case 500:
      return 'Máy chủ gặp sự cố khi xử lý yêu cầu (HTTP 500). Vui lòng thử lại.';
    case 429:
      return 'Gửi yêu cầu quá nhanh (HTTP 429). Vui lòng đợi một lát rồi thử lại.';
    case 404:
      return 'Không tìm thấy dữ liệu yêu cầu (HTTP 404).';
    case 403:
      return 'Bạn không có quyền truy cập nội dung này (HTTP 403).';
    case 401:
      return 'Phiên đăng nhập đã hết hạn hoặc không hợp lệ (HTTP 401).';
    case 400:
      return 'Yêu cầu không hợp lệ (HTTP 400). Vui lòng kiểm tra lại.';
    default:
      return `Yêu cầu không thành công (HTTP ${status}). Vui lòng thử lại.`;
  }
}

/** Normalizes raw gateway status texts and browser fetch errors into Vietnamese UI messages. */
export function formatDisplayErrorMessage(
  error: Error | string,
  fallback = 'Đã xảy ra lỗi khi tải dữ liệu.'
): string {
  if (typeof error !== 'string' && error instanceof TypeError) {
    return NETWORK_CONNECTION_MESSAGE;
  }

  const raw = (typeof error === 'string' ? error : error.message || '').trim();
  if (!raw) return fallback;
  if (/^bad gateway$/i.test(raw)) return resolveHttpErrorMessage(502);
  if (/^service unavailable$/i.test(raw)) return resolveHttpErrorMessage(503);
  if (/^gateway timeout$/i.test(raw)) return resolveHttpErrorMessage(504);
  if (/^internal server error$/i.test(raw)) return resolveHttpErrorMessage(500);
  if (/^(failed to fetch|load failed|networkerror|fetch failed)/i.test(raw)) {
    return NETWORK_CONNECTION_MESSAGE;
  }
  return raw;
}
