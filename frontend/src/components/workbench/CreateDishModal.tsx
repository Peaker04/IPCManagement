import { useState, type FormEvent } from 'react';
import { Modal } from '../ui/modal';
import { Button } from '../ui/button';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { InlineBanner } from '../ui/inline-banner';
import { adminApi, type DishItem } from '../../api/adminApi';
import { DISH_TYPE_OPTIONS } from '../../constants/mrxConstants';

export interface CreateDishModalProps {
  isOpen: boolean;
  onClose: () => void;
  onCreated: (dish: DishItem) => void;
}

export function CreateDishModal({ isOpen, onClose, onCreated }: CreateDishModalProps) {
  const [dishName, setDishName] = useState('');
  const [dishType, setDishType] = useState('');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleClose = () => {
    if (isSubmitting) return;
    onClose();
  };

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (isSubmitting) return;
    const normalizedName = dishName.trim();
    if (!normalizedName) {
      setError('Vui lòng nhập tên món ăn.');
      return;
    }

    setIsSubmitting(true);
    setError(null);
    try {
      const created = await adminApi.createDish({
        dishName: normalizedName,
        dishType: dishType || undefined,
      });
      onCreated(created);
      onClose();
    } catch (cause: unknown) {
      setError(cause instanceof Error ? cause.message : 'Không thể tạo món ăn mới. Vui lòng thử lại.');
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <Modal
      isOpen={isOpen}
      onClose={handleClose}
      title="Thêm món ăn mới"
      description="Mã món sẽ tự tạo theo chuẩn hệ thống. Món mới chưa có BOM sẽ xuất hiện trong mục Món thiếu BOM."
      maxWidth="max-w-md"
      footer={
        <>
          <Button type="button" variant="outline" size="sm" onClick={handleClose} disabled={isSubmitting}>
            Hủy
          </Button>
          <Button
            type="submit"
            form="create-dish-modal-form"
            variant="default"
            size="sm"
            disabled={isSubmitting || !dishName.trim()}
            className="bg-slate-900 text-white hover:bg-slate-800"
          >
            {isSubmitting ? 'Đang tạo…' : 'Tạo món mới'}
          </Button>
        </>
      }
    >
      <form id="create-dish-modal-form" onSubmit={(event) => void handleSubmit(event)} className="space-y-4 text-xs text-slate-700">
        {error && (
          <InlineBanner variant="error" onClose={() => setError(null)}>
            {error}
          </InlineBanner>
        )}

        <div className="space-y-1">
          <label htmlFor="create-dish-name" className="block font-semibold text-slate-700">
            Tên món ăn <span className="text-rose-600">*</span>
          </label>
          <Input
            id="create-dish-name"
            type="text"
            value={dishName}
            onChange={(event) => {
              setDishName(event.target.value);
              if (error) setError(null);
            }}
            placeholder="Ví dụ: Cá thu kho tộ"
            maxLength={200}
            disabled={isSubmitting}
            autoFocus
            required
          />
        </div>

        <div className="space-y-1">
          <label htmlFor="create-dish-type" className="block font-semibold text-slate-700">
            Phân loại
          </label>
          <Select
            id="create-dish-type"
            aria-label="Phân loại món ăn"
            value={dishType}
            disabled={isSubmitting}
            onChange={(event) => setDishType(event.target.value)}
            options={[
              { value: '', label: 'Chưa phân loại' },
              ...DISH_TYPE_OPTIONS.map((option) => ({ value: option, label: option })),
            ]}
          />
        </div>

        <p className="text-xs text-slate-500 leading-relaxed">
          Sau khi tạo, bạn có thể bấm trực tiếp vào tên món hoặc nút Chỉnh sửa BOM để khai báo định lượng nguyên liệu.
        </p>
      </form>
    </Modal>
  );
}
