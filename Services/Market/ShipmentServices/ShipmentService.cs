using AppGroupCar.DTO.RequestDTO.Market.Shipment;
using AppGroupCar.DTO.ResponseDTO.Market.ShipmentDTO;
using AppGroupCar.Entities.Market;
using AppGroupCar.Entities.Wallet;
using AppGroupCar.Exceptions;
using AppGroupCar.Repositories.BaseRepo;
using AppGroupCar.Services.Wallet;
using Microsoft.EntityFrameworkCore;

namespace AppGroupCar.Services.Market.ShipmentServices
{
    public class ShipmentService(
            IBaseRepository<Shipment> _shipmentRepo,
            IEscrowService _escrowService
        ) : IShipmentService
    {
        public async Task<GetShipmentDetailDTO> GetDetailByIdAsync(Guid userId, Guid shipmentId)
        {
            if (userId == Guid.Empty || shipmentId == Guid.Empty)
            {
                throw new AppException(400, "ID không hợp lệ");
            }

            var detail = await _shipmentRepo.GetQueryable()
                .AsNoTracking()
                .Where(s => s.Id == shipmentId && s.ShipmentOffer != null && s.ShipmentOffer.Request != null)
                .Select(s => new
                {
                    Shipment = s,
                    ShipmentOffer = s.ShipmentOffer!,
                    ShipmentRequest = s.ShipmentOffer!.Request,
                    Driver = s.ShipmentOffer.Driver,
                    Vehicle = s.ShipmentOffer.Vehicle
                })
                .FirstOrDefaultAsync();

            if (detail == null)
            {
                throw new AppException(404, "Không tìm thấy đơn hàng");
            }

            var isOwner = detail.ShipmentOffer.DriverId == userId ||
                          detail.ShipmentRequest.CustomerId == userId;
            if (!isOwner)
            {
                throw new AppException(403, "Bạn không được phép xem đơn hàng này");
            }

            return new GetShipmentDetailDTO
            {
                Shipment = new ShipmentInfoDTO
                {
                    Id = detail.Shipment.Id,
                    CreatedAt = detail.Shipment.CreatedAt,
                    LastUpdateAt = detail.Shipment.LastUpdateAt,
                    DeleteAt = detail.Shipment.DeleteAt,
                    ShipmentOfferId = detail.Shipment.ShipmentOfferId,
                    ShipmentStatus = detail.Shipment.ShipmentStatus,
                    PaymentStatus = detail.Shipment.PaymentStatus
                },
                ShipmentOffer = new ShipmentOfferInfoDTO
                {
                    Id = detail.ShipmentOffer.Id,
                    CreatedAt = detail.ShipmentOffer.CreatedAt,
                    LastUpdateAt = detail.ShipmentOffer.LastUpdateAt,
                    DeleteAt = detail.ShipmentOffer.DeleteAt,
                    RequestId = detail.ShipmentOffer.RequestId,
                    OfferId = detail.ShipmentOffer.OfferId,
                    DriverId = detail.ShipmentOffer.DriverId,
                    VehicleId = detail.ShipmentOffer.VehicleId,
                    ProposedPrice = detail.ShipmentOffer.ProposedPrice,
                    Status = detail.ShipmentOffer.Status
                },
                ShipmentRequest = new ShipmentRequestInfoDTO
                {
                    Id = detail.ShipmentRequest.Id,
                    CreatedAt = detail.ShipmentRequest.CreatedAt,
                    LastUpdateAt = detail.ShipmentRequest.LastUpdateAt,
                    DeleteAt = detail.ShipmentRequest.DeleteAt,
                    CustomerId = detail.ShipmentRequest.CustomerId,
                    PickupLocationId = detail.ShipmentRequest.PickupLocationId,
                    DropoffLocationId = detail.ShipmentRequest.DropoffLocationId,
                    DeliveryDate = detail.ShipmentRequest.DeliveryDate,
                    Weight = detail.ShipmentRequest.Weight,
                    Volume = detail.ShipmentRequest.Volume,
                    Description = detail.ShipmentRequest.Description,
                    IsFragile = detail.ShipmentRequest.IsFragile,
                    HandlingNote = detail.ShipmentRequest.HandlingNote,
                    Status = detail.ShipmentRequest.Status,
                    ImageUrl = detail.ShipmentRequest.ImageUrl
                },
                Driver = detail.Driver != null ? new DriverInfoDTO
                {
                    Id = detail.Driver.Id,
                    Name = detail.Driver.Name,
                    LicenseNumber = detail.Driver.LicenseNumber,
                    LicenseClass = detail.Driver.LicenseClass,
                    DriverRatingAverage = detail.Driver.DriverRatingAverage,
                    DriverRatingCount = detail.Driver.DriverRatingCount
                } : null,
                Vehicle = detail.Vehicle != null ? new VehicleInfoDTO
                {
                    Id = detail.Vehicle.Id,
                    PlateNumber = detail.Vehicle.PlateNumber,
                    Brand = detail.Vehicle.Brand,
                    SeatCapacity = detail.Vehicle.SeatCapacity,
                    UrlImage = detail.Vehicle.UrlImage
                } : null
            };
        }

        public async Task<GetShipmentDetailDTO> GetDetailByOfferIdAsync(Guid userId, Guid shipmentOfferId)
        {
            if (userId == Guid.Empty || shipmentOfferId == Guid.Empty)
            {
                throw new AppException(400, "ID không hợp lệ");
            }

            var shipment = await _shipmentRepo.GetQueryable()
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ShipmentOfferId == shipmentOfferId)
                ?? throw new AppException(404, "Không tìm thấy đơn hàng");

            return await GetDetailByIdAsync(userId, shipment.Id);
        }

        public async Task<IEnumerable<GetShipmentDTO>> GetMyShipmentsAsync(Guid userId)
        {
            if (userId == Guid.Empty)
            {
                throw new AppException(400, "ID không hợp lệ");
            }

            var shipments = await _shipmentRepo.GetQueryable()
                .AsNoTracking()
                .Where(s => s.ShipmentOffer != null &&
                            (s.ShipmentOffer.DriverId == userId ||
                             s.ShipmentOffer.Request.CustomerId == userId))
                .Select(s => new GetShipmentDTO
                {
                    Id = s.Id,
                    OfferId = s.ShipmentOffer!.OfferId,
                    ShipmentOfferId = s.ShipmentOfferId,
                    DeliveryDate = s.ShipmentOffer.Request != null
                        ? s.ShipmentOffer.Request.DeliveryDate
                        : DateTime.MinValue,
                    ShipmentStatus = s.ShipmentStatus,
                    PaymentStatus = s.PaymentStatus,
                    Weight = s.ShipmentOffer.Request != null ? s.ShipmentOffer.Request.Weight : 0,
                    Volume = s.ShipmentOffer.Request != null ? s.ShipmentOffer.Request.Volume : 0,
                    ImageUrl = s.ShipmentOffer.Request != null ? s.ShipmentOffer.Request.ImageUrl : null,
                    PickupPoint = s.ShipmentOffer.Request != null ? new AppGroupCar.DTO.ResponseDTO.Market.Offer.LocationDetailDTO
                    {
                        LocationId = s.ShipmentOffer.Request.PickupLocationId,
                        LocationName = s.ShipmentOffer.Request.PickupLocation != null ? s.ShipmentOffer.Request.PickupLocation.Name : string.Empty
                    } : null!,
                    DropoffPoint = s.ShipmentOffer.Request != null ? new AppGroupCar.DTO.ResponseDTO.Market.Offer.LocationDetailDTO
                    {
                        LocationId = s.ShipmentOffer.Request.DropoffLocationId,
                        LocationName = s.ShipmentOffer.Request.DropoffLocation != null ? s.ShipmentOffer.Request.DropoffLocation.Name : string.Empty
                    } : null!
                })
                .ToListAsync();

            return shipments;
        }

        public async Task ReturnDelivery(Guid shipmentId)
        {
            var shipment = await _shipmentRepo.GetByIdAsync(shipmentId) ?? throw new AppException(404, "Không tồn tại đơn hàng");
            shipment.ShipmentStatus = ShipmentStatus.Return;
            shipment.Price = shipment.Price * 2;

            _shipmentRepo.Update(shipment);
            await _shipmentRepo.SaveChangesAsync();
            return;
        }

        public async Task Compelete(Guid shipmentId)
        {
            var shipment = await _shipmentRepo.GetByIdAsync(shipmentId) ?? throw new AppException(404, "Không tồn tại đơn hàng");
            if (shipment.DeleteAt != null)
            {
                throw new AppException(404, "Không tồn tại đơn hàng");
            }

            shipment.ShipmentStatus = ShipmentStatus.Delivered;
            shipment.DeliveredDate = DateTime.UtcNow;

            _shipmentRepo.Update(shipment);
            await _shipmentRepo.SaveChangesAsync();

            if (shipment.PaymentStatus == PaymentStatus.Paid)
            {
                await _escrowService.ReleaseEscrowByOrderAsync(
                    PaymentOrderType.TruckShipment,
                    shipment.Id,
                    "Giao hàng xe tải thành công");
            }
        }

        public async Task UpdateAsync(Guid userId, UpdateShipmentDTO request)
        {
            if (userId == Guid.Empty)
            {
                throw new AppException(400, "ID không hợp lệ");
            }

            var shipment = await _shipmentRepo.GetQueryable()
                .Include(s => s.ShipmentOffer)
                .ThenInclude(so => so!.Request)
                .FirstOrDefaultAsync(s => s.Id == request.Id)
                ?? throw new AppException(404, "Không tìm thấy bản ghi");

            if (shipment.ShipmentOffer == null)
            {
                throw new AppException(404, "Không tìm thấy thông tin đơn vận chuyển");
            }

            var isOwner = shipment.ShipmentOffer.DriverId == userId ||
                          (shipment.ShipmentOffer.Request != null && shipment.ShipmentOffer.Request.CustomerId == userId);
            if (!isOwner)
            {
                throw new AppException(403, "Bạn không được phép sửa đơn hàng này");
            }

            if (request.ShipmentStatus is not null)
            {
                shipment.ShipmentStatus = (ShipmentStatus)request.ShipmentStatus;
                if (shipment.ShipmentStatus == ShipmentStatus.Delivered)
                {
                    shipment.DeliveredDate ??= DateTime.UtcNow;
                }
            }

            if (request.PaymentStatus is not null)
            {
                shipment.PaymentStatus = (PaymentStatus)request.PaymentStatus;
            }

            _shipmentRepo.Update(shipment);
            await _shipmentRepo.SaveChangesAsync();

            if (shipment.ShipmentStatus == ShipmentStatus.Delivered && shipment.PaymentStatus == PaymentStatus.Paid)
            {
                await _escrowService.ReleaseEscrowByOrderAsync(
                    PaymentOrderType.TruckShipment,
                    shipment.Id,
                    "Giao hàng xe tải thành công");
            }
        }

        public async Task CancelAsync(Guid userId, Guid shipmentId)
        {
            if (userId == Guid.Empty || shipmentId == Guid.Empty)
            {
                throw new AppException(400, "ID không hợp lệ");
            }

            var shipment = await _shipmentRepo.GetQueryable()
                .Include(s => s.ShipmentOffer)
                    .ThenInclude(so => so!.Request)
                .Include(s => s.ShipmentOffer)
                    .ThenInclude(so => so!.Offer)
                .FirstOrDefaultAsync(s => s.Id == shipmentId)
                ?? throw new AppException(404, "Không tìm thấy bản ghi");

            if (shipment.DeleteAt != null)
            {
                throw new AppException(404, "Không tìm thấy bản ghi");
            }

            if (shipment.ShipmentOffer == null)
            {
                throw new AppException(404, "Không tìm thấy thông tin đơn vận chuyển");
            }

            var isDriver = shipment.ShipmentOffer.DriverId == userId;
            var isCustomer = shipment.ShipmentOffer.Request != null && shipment.ShipmentOffer.Request.CustomerId == userId;
            if (!isDriver && !isCustomer)
            {
                throw new AppException(403, "Bạn không được phép hủy đơn hàng này");
            }

            if (shipment.ShipmentStatus == ShipmentStatus.Delivered)
            {
                throw new AppException(400, "Không thể hủy đơn hàng đã giao");
            }

            if (shipment.ShipmentStatus == ShipmentStatus.Cancelled)
            {
                throw new AppException(400, "Đơn hàng đã bị hủy");
            }

            if (shipment.ShipmentStatus == ShipmentStatus.Return)
            {
                throw new AppException(400, "Không thể hủy đơn hàng đang hoàn trả");
            }

            var rawDeliveryDate = shipment.ShipmentOffer.Request?.DeliveryDate
                ?? shipment.ShipmentOffer.Offer?.DepartureTime
                ?? DateTime.UtcNow;
            var deliveryDateUtc = rawDeliveryDate.Kind == DateTimeKind.Utc
                ? rawDeliveryDate
                : DateTime.SpecifyKind(rawDeliveryDate, DateTimeKind.Utc);

            if (shipment.PaymentStatus == PaymentStatus.Paid)
            {
                if (isDriver)
                {
                    await _escrowService.RefundFullByProviderCancelAsync(
                        PaymentOrderType.TruckShipment,
                        shipment.Id,
                        "Tài xế hủy đơn vận chuyển xe tải");
                }
                else
                {
                    await _escrowService.RefundByCustomerCancelAsync(
                        PaymentOrderType.TruckShipment,
                        shipment.Id,
                        deliveryDateUtc,
                        "Khách hàng hủy đơn vận chuyển xe tải");
                }

                shipment.PaymentStatus = PaymentStatus.Refunded;
            }
            else if (!isDriver && (deliveryDateUtc - DateTime.UtcNow).TotalHours < 4)
            {
                throw new AppException(400, "Không thể hủy đơn trong vòng 4 giờ trước giờ khởi hành");
            }

            shipment.ShipmentStatus = ShipmentStatus.Cancelled;
            _shipmentRepo.Update(shipment);
            await _shipmentRepo.SaveChangesAsync();
        }

        public async Task DriverUpdateStatusAsync(Guid userId, UpdateShipmentStatusDTO request)
        {
            if (userId == Guid.Empty || request.ShipmentId == Guid.Empty)
            {
                throw new AppException(400, "ID không hợp lệ");
            }

            var shipment = await _shipmentRepo.GetQueryable()
                .Include(s => s.ShipmentOffer)
                .FirstOrDefaultAsync(s => s.Id == request.ShipmentId)
                ?? throw new AppException(404, "Không tìm thấy bản ghi");

            if (shipment.ShipmentOffer == null)
            {
                throw new AppException(404, "Không tìm thấy thông tin đơn vận chuyển");
            }

            if (shipment.ShipmentOffer.DriverId != userId)
            {
                throw new AppException(403, "Bạn không phải là tài xế của chuyến đi này");
            }

            shipment.ShipmentStatus = request.ShipmentStatus;

            if (request.ShipmentStatus == ShipmentStatus.Delivered)
            {
                shipment.DeliveredDate = DateTime.UtcNow;
            }

            _shipmentRepo.Update(shipment);
            await _shipmentRepo.SaveChangesAsync();

            if (request.ShipmentStatus == ShipmentStatus.Delivered && shipment.PaymentStatus == PaymentStatus.Paid)
            {
                await _escrowService.ReleaseEscrowByOrderAsync(
                    PaymentOrderType.TruckShipment,
                    shipment.Id,
                    "Giao hàng xe tải thành công");
            }
        }
    }
}
